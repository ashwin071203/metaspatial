using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Metaspatial.Contracts;
using Metaspatial.Contracts.Auth;
using Metaspatial.Contracts.Inventory;
using Metaspatial.Contracts.Network;
using Metaspatial.Contracts.Simulation;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;

namespace Metaspatial.Tests.Api;

[Collection(ApiCollection.Name)]
public class SimulationTests(ApiFactory api)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private async Task<(HttpClient C, Guid Ws)> As(string email)
    {
        var c = await api.LoginAsync(email);
        var ws = (await c.GetFromJsonAsync<MeResponse>("/api/v1/auth/me", Json))!.Memberships.Single().WorkspaceId;
        return (c, ws);
    }

    private static async Task<SimulationStateDto> Control(HttpClient c, Guid ws, object body)
    {
        var res = await c.PostAsJsonAsync($"/api/v1/workspaces/{ws}/simulation/control", body);
        Assert.True(res.IsSuccessStatusCode, await res.Content.ReadAsStringAsync());
        return (await res.Content.ReadFromJsonAsync<SimulationStateDto>(Json))!;
    }

    private static async Task<Dictionary<Guid, int>> OnHand(HttpClient c, Guid ws) =>
        (await c.GetFromJsonAsync<PagedResult<InventoryRowDto>>($"/api/v1/workspaces/{ws}/inventory?pageSize=200", Json))!
        .Items.ToDictionary(i => i.BalanceId, i => i.OnHand);

    [Fact]
    public async Task Viewer_can_read_the_clock_but_not_control_it()
    {
        var (c, ws) = await As("viewer@southern.example");
        var state = (await c.GetFromJsonAsync<SimulationStateDto>($"/api/v1/workspaces/{ws}/simulation", Json))!;
        Assert.False(state.Running);
        Assert.Contains(600, state.AllowedSpeeds);

        var res = await c.PostAsJsonAsync($"/api/v1/workspaces/{ws}/simulation/control", new { action = "play" });
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
    }

    [Fact]
    public async Task Stepping_three_days_moves_stock_and_shipments_and_reset_restores_the_baseline()
    {
        var (c, ws) = await As("planner@southern.example");
        var start = (await c.GetFromJsonAsync<SimulationStateDto>($"/api/v1/workspaces/{ws}/simulation", Json))!;
        var stockBefore = await OnHand(c, ws);
        try
        {
            for (var i = 0; i < 24; i++) await Control(c, ws, new { action = "step", stepMinutes = 180 });

            var state = (await c.GetFromJsonAsync<SimulationStateDto>($"/api/v1/workspaces/{ws}/simulation", Json))!;
            Assert.Equal(start.SimulationTime.AddHours(72), state.SimulationTime);

            var events = (await c.GetFromJsonAsync<List<SimulationEventDto>>($"/api/v1/workspaces/{ws}/simulation/events?limit=200", Json))!;
            Assert.Contains(events, e => e.Kind == "ShipmentDelivered");
            Assert.Contains(events, e => e.Kind == "ShipmentDeparted" && e.Title.StartsWith("SHP-26-1005"));
            Assert.Contains(events, e => e.Kind == "Stockout"); // Coimbatore starts with under 3 days of TV/phone cover

            var net = (await c.GetFromJsonAsync<NetworkSnapshotDto>($"/api/v1/workspaces/{ws}/network", Json))!;
            Assert.DoesNotContain(net.Shipments, s => s.Number == "SHP-26-1001"); // arrived, no longer active
            // The nightly linehaul (20:00 IST) keeps the network moving: new shipments depart, the long Hyderabad run is still on the road.
            Assert.Contains(events, e => e.Kind == "ShipmentDeparted" && e.Title.StartsWith("SHP-26-1006"));
            Assert.Contains(net.Shipments, s => s.Status == "InTransit" && string.CompareOrdinal(s.Number, "SHP-26-1005") > 0);
            Assert.Equal(state.SimulationTime, net.SimulationTime);

            var stockAfter = await OnHand(c, ws);
            Assert.NotEqual(stockBefore, stockAfter);
        }
        finally
        {
            var reset = await Control(c, ws, new { action = "reset" });
            Assert.Equal(start.SimulationTime, reset.SimulationTime);
        }

        Assert.Equal(stockBefore, await OnHand(c, ws));
        var afterReset = (await c.GetFromJsonAsync<NetworkSnapshotDto>($"/api/v1/workspaces/{ws}/network", Json))!;
        Assert.Contains(afterReset.Shipments, s => s.Number == "SHP-26-1001" && s.Status == "InTransit");
        Assert.Contains(afterReset.Shipments, s => s.Number == "SHP-26-1005" && s.Status == "Planned");
        Assert.DoesNotContain(afterReset.Shipments, s => string.CompareOrdinal(s.Number, "SHP-26-1005") > 0);
    }

    [Fact]
    public async Task Same_end_time_gives_the_same_result_regardless_of_step_size()
    {
        var (c, ws) = await As("planner@southern.example");
        try
        {
            await Control(c, ws, new { action = "step", stepMinutes = 1440 });
            var oneStep = await OnHand(c, ws);
            await Control(c, ws, new { action = "reset" });

            for (var i = 0; i < 48; i++) await Control(c, ws, new { action = "step", stepMinutes = 30 });
            Assert.Equal(oneStep, await OnHand(c, ws));
        }
        finally { await Control(c, ws, new { action = "reset" }); }
    }

    [Fact]
    public async Task Controls_are_validated_and_audited()
    {
        var (c, ws) = await As("planner@southern.example");
        try
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity,
                (await c.PostAsJsonAsync($"/api/v1/workspaces/{ws}/simulation/control", new { action = "play", speed = 7 })).StatusCode);
            Assert.Equal(HttpStatusCode.UnprocessableEntity,
                (await c.PostAsJsonAsync($"/api/v1/workspaces/{ws}/simulation/control", new { action = "rewind" })).StatusCode);

            var playing = await Control(c, ws, new { action = "play", speed = 3600 });
            Assert.True(playing.Running);
            Assert.Equal(3600, playing.Speed);
            Assert.Equal(HttpStatusCode.Conflict,
                (await c.PostAsJsonAsync($"/api/v1/workspaces/{ws}/simulation/control", new { action = "step" })).StatusCode);
            Assert.False((await Control(c, ws, new { action = "pause" })).Running);
        }
        finally { await Control(c, ws, new { action = "reset" }); }

        var (admin, _) = await As("admin@southern.example");
        var audit = (await admin.GetFromJsonAsync<JsonElement>($"/api/v1/workspaces/{ws}/audit?action=simulation.play", Json));
        Assert.True(audit.GetProperty("total").GetInt32() >= 1);
    }

    [Fact]
    public async Task Other_tenants_cannot_control_or_read_the_simulation()
    {
        var (_, southern) = await As("planner@southern.example");
        var (north, _) = await As("admin@northwind.example");
        Assert.Equal(HttpStatusCode.NotFound, (await north.GetAsync($"/api/v1/workspaces/{southern}/simulation")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await north.PostAsJsonAsync($"/api/v1/workspaces/{southern}/simulation/control", new { action = "play" })).StatusCode);
    }

    private async Task<HubConnection> ConnectHub(string? email)
    {
        string? cookie = null;
        if (email is not null)
        {
            var raw = api.CreateClient(new() { HandleCookies = false });
            raw.DefaultRequestHeaders.Add("X-Metaspatial-Client", "tests");
            var res = await raw.PostAsJsonAsync("/api/v1/auth/login", new { email, password = ApiFactory.DemoPassword });
            res.EnsureSuccessStatusCode();
            cookie = string.Join("; ", res.Headers.GetValues("Set-Cookie").Select(h => h.Split(';')[0]));
        }
        return new HubConnectionBuilder()
            .WithUrl(new Uri(api.Server.BaseAddress, "/api/v1/hubs/workspace"), o =>
            {
                o.HttpMessageHandlerFactory = _ => api.Server.CreateHandler();
                o.Transports = HttpTransportType.LongPolling;
                o.Headers["X-Metaspatial-Client"] = "tests";
                if (cookie is not null) o.Headers["Cookie"] = cookie;
            })
            .Build();
    }

    [Fact]
    public async Task Hub_pushes_clock_and_events_to_members_only()
    {
        var (c, ws) = await As("planner@southern.example");

        await using var hub = await ConnectHub("viewer@southern.example");
        var clock = new TaskCompletionSource<SimulationStateDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        var events = new TaskCompletionSource<List<SimulationEventDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        hub.On<SimulationStateDto>("clock", s => clock.TrySetResult(s));
        hub.On<List<SimulationEventDto>>("events", e => events.TrySetResult(e));
        await hub.StartAsync();
        Assert.True(await hub.InvokeAsync<bool>("JoinWorkspace", ws));

        try
        {
            var stepped = await Control(c, ws, new { action = "step", stepMinutes = 720 });
            var pushed = await clock.Task.WaitAsync(TimeSpan.FromSeconds(15));
            Assert.Equal(stepped.SimulationTime, pushed.SimulationTime);
            Assert.NotEmpty(await events.Task.WaitAsync(TimeSpan.FromSeconds(15)));
        }
        finally { await Control(c, ws, new { action = "reset" }); }

        await using var outsider = await ConnectHub("admin@northwind.example");
        await outsider.StartAsync();
        await Assert.ThrowsAsync<HubException>(() => outsider.InvokeAsync<bool>("JoinWorkspace", ws));

        await using var anonymous = await ConnectHub(null);
        await Assert.ThrowsAnyAsync<Exception>(() => anonymous.StartAsync());
    }
}
