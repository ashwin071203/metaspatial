using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Metaspatial.Contracts;
using Metaspatial.Contracts.Auth;
using Metaspatial.Contracts.Inventory;
using Metaspatial.Contracts.Network;
using Metaspatial.Contracts.Scenarios;
using Metaspatial.Contracts.Simulation;

namespace Metaspatial.Tests.Api;

[Collection(ApiCollection.Name)]
public class ScenarioTests(ApiFactory api)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private async Task<(HttpClient C, Guid Ws)> As(string email)
    {
        var c = await api.LoginAsync(email);
        var ws = (await c.GetFromJsonAsync<MeResponse>("/api/v1/auth/me", Json))!.Memberships.Single().WorkspaceId;
        return (c, ws);
    }

    private static async Task<T> Ok<T>(HttpResponseMessage res)
    {
        Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        return (await res.Content.ReadFromJsonAsync<T>(Json))!;
    }

    private static async Task<SimulationStateDto> Control(HttpClient c, Guid ws, object body) =>
        await Ok<SimulationStateDto>(await c.PostAsJsonAsync($"/api/v1/workspaces/{ws}/simulation/control", body));

    private static Task<SimulationStateDto> Step(HttpClient c, Guid ws, int minutes) => Control(c, ws, new { action = "step", stepMinutes = minutes });

    private static async Task<Dictionary<Guid, int>> OnHand(HttpClient c, Guid ws) =>
        (await c.GetFromJsonAsync<PagedResult<InventoryRowDto>>($"/api/v1/workspaces/{ws}/inventory?pageSize=200", Json))!
        .Items.ToDictionary(i => i.BalanceId, i => i.OnHand);

    private static async Task<NetworkSnapshotDto> Network(HttpClient c, Guid ws) =>
        (await c.GetFromJsonAsync<NetworkSnapshotDto>($"/api/v1/workspaces/{ws}/network", Json))!;

    private static Task<ScenarioDetailDto> RunScenario(HttpClient c, Guid ws, object body) =>
        c.PostAsJsonAsync($"/api/v1/workspaces/{ws}/scenarios", body).ContinueWith(t => Ok<ScenarioDetailDto>(t.Result)).Unwrap();

    [Fact]
    public async Task Viewer_can_read_the_studio_but_not_change_the_simulation()
    {
        var (c, ws) = await As("viewer@southern.example");
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync($"/api/v1/workspaces/{ws}/scenarios")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync($"/api/v1/workspaces/{ws}/checkpoints")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync($"/api/v1/workspaces/{ws}/disruptions")).StatusCode);

        var spike = new { kind = "DemandSpike", percent = 50, startHours = 0, durationHours = 24 };
        Assert.Equal(HttpStatusCode.Forbidden, (await c.PostAsJsonAsync($"/api/v1/workspaces/{ws}/scenarios",
            new { name = "x", horizonDays = 2, disruptions = new[] { spike } })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await c.PostAsJsonAsync($"/api/v1/workspaces/{ws}/disruptions",
            new { disruptions = new[] { spike } })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await c.PostAsJsonAsync($"/api/v1/workspaces/{ws}/checkpoints", new { name = "x" })).StatusCode);
    }

    [Fact]
    public async Task A_live_lane_closure_delays_trucks_on_the_road_and_reset_clears_it()
    {
        var (c, ws) = await As("logistics@southern.example");
        var start = (await c.GetFromJsonAsync<SimulationStateDto>($"/api/v1/workspaces/{ws}/simulation", Json))!;
        var before = await Network(c, ws);
        var moving = before.Shipments.First(s => s.Number == "SHP-26-1001");
        try
        {
            var injected = await Ok<List<LiveDisruptionDto>>(await c.PostAsJsonAsync($"/api/v1/workspaces/{ws}/disruptions",
                new { disruptions = new[] { new { kind = "LaneClosure", laneId = moving.LaneId, startHours = 0, durationHours = 24 } }, note = "Flooding" }));
            var closure = Assert.Single(injected);
            Assert.Equal("Active", closure.Status);
            Assert.Contains("Lane closure", closure.Label);
            Assert.True((await Network(c, ws)).Lanes.Single(l => l.Id == moving.LaneId).IsDisrupted);

            await Step(c, ws, 60);
            var events = (await c.GetFromJsonAsync<List<SimulationEventDto>>($"/api/v1/workspaces/{ws}/simulation/events?limit=200", Json))!;
            Assert.Contains(events, e => e.Kind == "DisruptionStarted");
            Assert.Contains(events, e => e.Kind == "ShipmentDelayed" && e.Title.StartsWith("SHP-26-1001"));
            var delayed = (await Network(c, ws)).Shipments.Single(s => s.Number == "SHP-26-1001");
            Assert.Equal("Delayed", delayed.Status);
            Assert.Equal(moving.Eta.AddHours(24), delayed.Eta);

            // Cancelling ends it now; the lane reopens.
            var cancelled = await Ok<LiveDisruptionDto>(await c.PostAsync($"/api/v1/workspaces/{ws}/disruptions/{closure.Id}/cancel", null));
            Assert.Equal("Cancelled", cancelled.Status);
            Assert.False((await Network(c, ws)).Lanes.Single(l => l.Id == moving.LaneId).IsDisrupted);
            Assert.Equal(HttpStatusCode.UnprocessableEntity,
                (await c.PostAsync($"/api/v1/workspaces/{ws}/disruptions/{closure.Id}/cancel", null)).StatusCode);
        }
        finally { await Control(c, ws, new { action = "reset" }); }

        Assert.Empty((await c.GetFromJsonAsync<List<LiveDisruptionDto>>($"/api/v1/workspaces/{ws}/disruptions", Json))!);
        Assert.Equal(moving.Eta, (await Network(c, ws)).Shipments.Single(s => s.Number == "SHP-26-1001").Eta);
        Assert.Equal(start.SimulationTime, (await c.GetFromJsonAsync<SimulationStateDto>($"/api/v1/workspaces/{ws}/simulation", Json))!.SimulationTime);
    }

    [Fact]
    public async Task Restoring_a_checkpoint_replays_the_same_future()
    {
        var (c, ws) = await As("planner@southern.example");
        Guid? cpId = null;
        try
        {
            await Step(c, ws, 360);
            var at = (await c.GetFromJsonAsync<SimulationStateDto>($"/api/v1/workspaces/{ws}/simulation", Json))!.SimulationTime;
            var stockAtCheckpoint = await OnHand(c, ws);
            var cp = await Ok<CheckpointDto>(await c.PostAsJsonAsync($"/api/v1/workspaces/{ws}/checkpoints", new { name = "Morning of day 1" }));
            cpId = cp.Id;
            Assert.Equal(at, cp.SimulationTime);
            Assert.True(cp.Positions > 0);

            for (var i = 0; i < 6; i++) await Step(c, ws, 240); // through a linehaul and a supplier receipt
            var future = await OnHand(c, ws);
            var futureShipments = (await Network(c, ws)).Shipments.Select(s => (s.Number, s.Status, s.Eta)).OrderBy(x => x.Number).ToList();
            Assert.NotEqual(stockAtCheckpoint, future);

            var restored = await Ok<SimulationStateDto>(await c.PostAsync($"/api/v1/workspaces/{ws}/checkpoints/{cp.Id}/restore", null));
            Assert.Equal(at, restored.SimulationTime);
            Assert.False(restored.Running);
            Assert.Equal(stockAtCheckpoint, await OnHand(c, ws));
            var events = (await c.GetFromJsonAsync<List<SimulationEventDto>>($"/api/v1/workspaces/{ws}/simulation/events?limit=200", Json))!;
            Assert.DoesNotContain(events, e => e.OccurredAt > at);
            Assert.Contains(events, e => e.Kind == "CheckpointRestored");

            await Step(c, ws, 1440); // one big step this time
            Assert.Equal(future, await OnHand(c, ws));
            Assert.Equal(futureShipments, (await Network(c, ws)).Shipments.Select(s => (s.Number, s.Status, s.Eta)).OrderBy(x => x.Number).ToList());
        }
        finally
        {
            await Control(c, ws, new { action = "reset" });
            if (cpId is { } id) Assert.Equal(HttpStatusCode.NoContent, (await c.DeleteAsync($"/api/v1/workspaces/{ws}/checkpoints/{id}")).StatusCode);
        }
    }

    [Fact]
    public async Task The_control_world_matches_the_live_simulation_and_a_demand_spike_loses_more_sales()
    {
        var (c, ws) = await As("planner@southern.example");
        var stockBefore = await OnHand(c, ws);
        var request = new
        {
            name = "Festival rush",
            description = "Smartphone demand doubles for two days",
            horizonDays = 3,
            disruptions = new[] { new { kind = "DemandSpike", percent = 100, category = "Smartphones", startHours = 6, durationHours = 48 } },
        };
        var first = await RunScenario(c, ws, request);
        Assert.Equal("Completed", first.Scenario.Status);
        Assert.Matches(@"^SCN-\d{4}$", first.Scenario.Number);
        Assert.Equal(stockBefore, await OnHand(c, ws)); // what-ifs never touch the live state

        var r = first.Result!;
        Assert.Equal(4, r.Control.Days.Count);
        Assert.Equal(4, r.Variant.Days.Count);
        Assert.Equal(r.Control.Days[0].Sites, r.Variant.Days[0].Sites);
        Assert.True(r.Variant.Kpis.DemandUnits > r.Control.Kpis.DemandUnits);
        Assert.True(r.Variant.Kpis.LostUnits >= r.Control.Kpis.LostUnits);
        Assert.True(r.Variant.Kpis.LostMargin >= r.Control.Kpis.LostMargin);
        Assert.Equal(r.Control.Kpis.DemandUnits, r.Control.Days.Sum(d => d.Demand));
        Assert.Contains(r.Variant.Events, e => e.Kind == "DisruptionStarted" && e.Title.Contains("Smartphones"));

        // Deterministic: the same request gives the same comparison.
        var second = await RunScenario(c, ws, request);
        Assert.Equal(r.Control.Kpis, second.Result!.Control.Kpis);
        Assert.Equal(r.Variant.Kpis, second.Result.Variant.Kpis);

        // The control branch runs the live engine: three live days end where the control world ends.
        try
        {
            for (var i = 0; i < 3; i++) await Step(c, ws, 1440);
            var rows = (await c.GetFromJsonAsync<PagedResult<InventoryRowDto>>($"/api/v1/workspaces/{ws}/inventory?pageSize=200", Json))!.Items;
            foreach (var site in r.Control.Days[3].Sites)
                Assert.Equal(rows.Where(x => x.WarehouseId == site.WarehouseId).Sum(x => x.Available), site.Available);
        }
        finally { await Control(c, ws, new { action = "reset" }); }

        var csv = await c.GetAsync($"/api/v1/workspaces/{ws}/scenarios/{first.Scenario.Id}/report.csv");
        Assert.Equal("text/csv", csv.Content.Headers.ContentType?.MediaType);
        var text = await csv.Content.ReadAsStringAsync();
        Assert.Contains("SIMULATED DATA", text);
        Assert.Contains("Lost sales (units)", text);

        var list = (await c.GetFromJsonAsync<List<ScenarioSummaryDto>>($"/api/v1/workspaces/{ws}/scenarios", Json))!;
        Assert.Contains(list, s => s.Id == first.Scenario.Id && s.DisruptionCount == 1);
    }

    [Fact]
    public async Task Closures_and_supplier_delays_show_up_in_the_variant_and_can_be_injected_live()
    {
        var (c, ws) = await As("director@southern.example");
        var net = await Network(c, ws);
        var hub = net.Warehouses.First(w => w.Kind == "Hub");
        var hubLanes = net.Lanes.Where(l => l.OriginWarehouseId == hub.Id || l.DestinationWarehouseId == hub.Id).ToList();
        var detail = await RunScenario(c, ws, new
        {
            name = "Hub cut off",
            horizonDays = 4,
            disruptions = hubLanes.Select(l => (object)new { kind = "LaneClosure", laneId = l.Id, startHours = 0, durationHours = 72 })
                .Append(new { kind = "SupplierDelay", warehouseId = hub.Id, startHours = 0, durationHours = 96 }).ToArray(),
        });
        var r = detail.Result!;
        Assert.True(r.Variant.Kpis.ShipmentsDelivered < r.Control.Kpis.ShipmentsDelivered);
        Assert.True(r.Variant.Kpis.LostUnits >= r.Control.Kpis.LostUnits);
        Assert.All(r.Variant.Days.Skip(1).Take(2), d => Assert.All(d.Lanes.Where(l => hubLanes.Any(h => h.Id == l.LaneId)), l => Assert.True(l.Closed)));
        Assert.All(r.Control.Days, d => Assert.DoesNotContain(d.Lanes, l => l.Closed));
        Assert.True(detail.CanInject);

        try
        {
            var live = await Ok<List<LiveDisruptionDto>>(await c.PostAsync($"/api/v1/workspaces/{ws}/scenarios/{detail.Scenario.Id}/inject", null));
            Assert.Equal(hubLanes.Count + 1, live.Count);
            Assert.All(live, d => Assert.Equal(detail.Scenario.Id, d.ScenarioId));
            Assert.All((await Network(c, ws)).Lanes.Where(l => hubLanes.Any(h => h.Id == l.Id)), l => Assert.True(l.IsDisrupted));
        }
        finally { await Control(c, ws, new { action = "reset" }); }
    }

    [Fact]
    public async Task Scenario_requests_are_validated()
    {
        var (c, ws) = await As("planner@southern.example");
        async Task Rejected(object body) =>
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await c.PostAsJsonAsync($"/api/v1/workspaces/{ws}/scenarios", body)).StatusCode);

        await Rejected(new { name = "x", horizonDays = 30, disruptions = new[] { new { kind = "DemandSpike", percent = 50, startHours = 0, durationHours = 24 } } });
        await Rejected(new { name = "x", horizonDays = 3, disruptions = Array.Empty<object>() });
        await Rejected(new { name = "x", horizonDays = 3, disruptions = new[] { new { kind = "LaneClosure", startHours = 0, durationHours = 24 } } });
        await Rejected(new { name = "x", horizonDays = 3, disruptions = new[] { new { kind = "DemandSpike", percent = 900, startHours = 0, durationHours = 24 } } });
        await Rejected(new { name = "x", horizonDays = 3, disruptions = new[] { new { kind = "DemandSpike", percent = 50, startHours = 80, durationHours = 24 } } });
        await Rejected(new { name = "x", horizonDays = 3, disruptions = new[] { new { kind = "Meteor", startHours = 0, durationHours = 24 } } });
        await Rejected(new { name = "", horizonDays = 3, disruptions = new[] { new { kind = "SupplierDelay", startHours = 0, durationHours = 24 } } });
    }

    [Fact]
    public async Task Other_tenants_cannot_see_or_run_scenarios()
    {
        var (c, southern) = await As("planner@southern.example");
        var mine = await RunScenario(c, southern, new
        {
            name = "Private", horizonDays = 1, disruptions = new[] { new { kind = "SupplierDelay", startHours = 0, durationHours = 24 } },
        });
        var (north, northWs) = await As("director@northwind.example");
        Assert.Equal(HttpStatusCode.NotFound, (await north.GetAsync($"/api/v1/workspaces/{southern}/scenarios")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await north.GetAsync($"/api/v1/workspaces/{northWs}/scenarios/{mine.Scenario.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await north.PostAsync($"/api/v1/workspaces/{northWs}/scenarios/{mine.Scenario.Id}/inject", null)).StatusCode);
    }
}
