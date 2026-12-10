using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Metaspatial.Contracts;
using Metaspatial.Contracts.Auth;
using Metaspatial.Contracts.Inventory;
using Metaspatial.Contracts.Network;
using Metaspatial.Contracts.Operations;
using Metaspatial.Contracts.Simulation;

namespace Metaspatial.Tests.Api;

[Collection(ApiCollection.Name)]
public class OperationsTests(ApiFactory api)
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

    private async Task Reset(Guid ws)
    {
        var (planner, _) = await As("planner@southern.example");
        await Ok<SimulationStateDto>(await planner.PostAsJsonAsync($"/api/v1/workspaces/{ws}/simulation/control", new { action = "reset" }));
    }

    private static async Task Step(HttpClient c, Guid ws, int minutes) =>
        await Ok<SimulationStateDto>(await c.PostAsJsonAsync($"/api/v1/workspaces/{ws}/simulation/control", new { action = "step", stepMinutes = minutes }));

    private static async Task<List<InventoryRowDto>> Inventory(HttpClient c, Guid ws) =>
        (await c.GetFromJsonAsync<PagedResult<InventoryRowDto>>($"/api/v1/workspaces/{ws}/inventory?pageSize=200", Json))!.Items.ToList();

    private static async Task<(InventoryRowDto Row, Guid HubId)> HubRow(HttpClient c, Guid ws, string sku)
    {
        var network = (await c.GetFromJsonAsync<NetworkSnapshotDto>($"/api/v1/workspaces/{ws}/network", Json))!;
        var hub = network.Warehouses.Single(w => w.Kind == "Hub");
        return ((await Inventory(c, ws)).Single(r => r.WarehouseId == hub.Id && r.Sku == sku), hub.Id);
    }

    [Fact]
    public async Task Suppliers_have_scorecards_from_seeded_history()
    {
        var (c, ws) = await As("viewer@southern.example");
        var suppliers = (await c.GetFromJsonAsync<List<SupplierScorecardDto>>($"/api/v1/workspaces/{ws}/procurement/suppliers", Json))!;
        Assert.Equal(6, suppliers.Count);
        Assert.All(suppliers, s => Assert.True(s.Delivered > 0 && s.OnTimeRate is > 0 and <= 1));
        // The least reliable suppliers sit at the bottom of the table.
        Assert.Contains("KNK", suppliers.OrderBy(s => s.OnTimeRate).Take(2).Select(s => s.Code));
        var pos = (await c.GetFromJsonAsync<List<PurchaseOrderDto>>($"/api/v1/workspaces/{ws}/procurement/purchase-orders?status=received", Json))!;
        Assert.Contains(pos, p => p.Source == "History" && p.Status is "Received" or "ReceivedLate");
    }

    [Fact]
    public async Task Viewer_and_finance_cannot_issue_or_award_and_logistics_cannot_buy()
    {
        foreach (var email in new[] { "viewer@southern.example", "finance@southern.example", "logistics@southern.example" })
        {
            var (c, ws) = await As(email);
            var res = await c.PostAsJsonAsync($"/api/v1/workspaces/{ws}/procurement/rfqs",
                new { productId = Guid.NewGuid(), warehouseId = Guid.NewGuid(), units = 10, neededInDays = 5 });
            Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        }
        var (viewer, vws) = await As("viewer@southern.example");
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.GetAsync($"/api/v1/workspaces/{vws}/finance/summary")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsJsonAsync($"/api/v1/workspaces/{vws}/logistics/dispatches",
            new { originWarehouseId = Guid.NewGuid(), destinationWarehouseId = Guid.NewGuid(), vehicleId = Guid.NewGuid(), departInHours = 0, lines = Array.Empty<object>() })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await viewer.GetAsync($"/api/v1/workspaces/{vws}/logistics")).StatusCode);
    }

    [Fact]
    public async Task Rfq_quotes_are_deterministic_and_award_places_a_po_the_engine_receives()
    {
        var (c, ws) = await As("procurement@southern.example");
        var (row, hubId) = await HubRow(c, ws, "AUD-KP-LITE");
        try
        {
            var rfq = await Ok<RfqDetailDto>(await c.PostAsJsonAsync($"/api/v1/workspaces/{ws}/procurement/rfqs",
                new { productId = row.ProductId, warehouseId = hubId, units = 100, neededInDays = 10, note = "Festive top-up" }));
            Assert.Equal("Open", rfq.Rfq.Status);
            Assert.Equal(["KNK", "KVR", "YMN"], rfq.Quotes.Select(q => q.SupplierCode).Order().ToArray()); // every Audio supplier quotes
            Assert.Single(rfq.Quotes, q => q.Recommended);
            Assert.True(rfq.Permissions.CanAward);
            Assert.All(rfq.Quotes, q => Assert.Equal(q.GoodsTotal + q.Freight, q.LandedTotal));

            // Reading again gives the same quotes.
            var again = (await c.GetFromJsonAsync<RfqDetailDto>($"/api/v1/workspaces/{ws}/procurement/rfqs/{rfq.Rfq.Id}", Json))!;
            Assert.Equal(rfq.Quotes.Select(q => (q.UnitPrice, q.Freight, q.LeadTimeHours)), again.Quotes.Select(q => (q.UnitPrice, q.Freight, q.LeadTimeHours)));

            var kvr = rfq.Quotes.Single(q => q.SupplierCode == "KVR");
            var awarded = await Ok<RfqDetailDto>(await c.PostAsJsonAsync($"/api/v1/workspaces/{ws}/procurement/rfqs/{rfq.Rfq.Id}/award", new { quoteId = kvr.Id }));
            Assert.Equal("Awarded", awarded.Rfq.Status);
            Assert.NotNull(awarded.Rfq.PurchaseOrderNumber);
            Assert.False(awarded.Permissions.CanAward);
            Assert.Equal(HttpStatusCode.UnprocessableEntity,
                (await c.PostAsJsonAsync($"/api/v1/workspaces/{ws}/procurement/rfqs/{rfq.Rfq.Id}/award", new { quoteId = kvr.Id })).StatusCode);

            var po = (await c.GetFromJsonAsync<List<PurchaseOrderDto>>($"/api/v1/workspaces/{ws}/procurement/purchase-orders?status=open", Json))!
                .Single(p => p.Number == awarded.Rfq.PurchaseOrderNumber);
            Assert.Equal("RFQ", po.Source);
            Assert.Equal(kvr.LandedTotal, po.TotalCost);
            Assert.Null(po.ReceivedAt);

            // KVR: 3 days' processing + transit, at most 72 h late. A week later it has arrived through the engine.
            var (planner, _) = await As("planner@southern.example");
            for (var d = 0; d < 7; d++) await Step(planner, ws, 1440);
            var received = (await c.GetFromJsonAsync<List<PurchaseOrderDto>>($"/api/v1/workspaces/{ws}/procurement/purchase-orders", Json))!
                .Single(p => p.Number == po.Number);
            Assert.Contains(received.Status, new[] { "Received", "ReceivedLate" });
            Assert.True(received.ReceivedAt >= po.PromisedArrival);
            var events = (await c.GetFromJsonAsync<List<SimulationEventDto>>($"/api/v1/workspaces/{ws}/simulation/events?limit=500", Json))!;
            if (received.Status == "ReceivedLate") Assert.Contains(events, e => e.Title.StartsWith($"{po.Number} received late"));

            // Finance sees the spend.
            var (finance, _) = await As("finance@southern.example");
            var summary = (await finance.GetFromJsonAsync<FinanceSummaryDto>($"/api/v1/workspaces/{ws}/finance/summary", Json))!;
            Assert.True(summary.Kpis.ProcurementSpend >= po.GoodsCost);
            Assert.Contains(summary.SpendBySupplier, s => s.Key == "KVR");
            Assert.Contains(summary.LandedCosts, p => p.Number == po.Number);
            Assert.True(summary.Kpis.TransportCost > 0); // nightly linehauls ran during the week
        }
        finally { await Reset(ws); }

        // Reset removes the run's RFQs and POs but keeps supplier history.
        Assert.Empty((await c.GetFromJsonAsync<List<RfqSummaryDto>>($"/api/v1/workspaces/{ws}/procurement/rfqs", Json))!);
        var after = (await c.GetFromJsonAsync<List<PurchaseOrderDto>>($"/api/v1/workspaces/{ws}/procurement/purchase-orders", Json))!;
        Assert.DoesNotContain(after, p => p.Source == "RFQ");
        Assert.Contains(after, p => p.Source == "History");
    }

    [Fact]
    public async Task Award_over_the_approval_limit_is_forbidden_and_audited()
    {
        var (c, ws) = await As("procurement@southern.example");
        var (row, hubId) = await HubRow(c, ws, "TV-VC-75");
        try
        {
            var rfq = await Ok<RfqDetailDto>(await c.PostAsJsonAsync($"/api/v1/workspaces/{ws}/procurement/rfqs",
                new { productId = row.ProductId, warehouseId = hubId, units = 40, neededInDays = 20 }));
            var quote = rfq.Quotes.First();
            Assert.True(quote.LandedTotal > rfq.Permissions.ApprovalLimit);
            var res = await c.PostAsJsonAsync($"/api/v1/workspaces/{ws}/procurement/rfqs/{rfq.Rfq.Id}/award", new { quoteId = quote.Id });
            Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
            Assert.Contains("approval limit", await res.Content.ReadAsStringAsync());
            var still = (await c.GetFromJsonAsync<RfqDetailDto>($"/api/v1/workspaces/{ws}/procurement/rfqs/{rfq.Rfq.Id}", Json))!;
            Assert.Equal("Open", still.Rfq.Status);

            var (admin, _) = await As("admin@southern.example");
            var audit = await admin.GetStringAsync($"/api/v1/workspaces/{ws}/audit?action=rfq.award&pageSize=50");
            Assert.Contains("rfq.award", audit);
            Assert.Contains("Denied", audit);

            // Cancelling closes it.
            var cancelled = await Ok<RfqDetailDto>(await c.PostAsync($"/api/v1/workspaces/{ws}/procurement/rfqs/{rfq.Rfq.Id}/cancel", null));
            Assert.Equal("Cancelled", cancelled.Rfq.Status);
        }
        finally { await Reset(ws); }
    }

    [Fact]
    public async Task Dispatch_validates_plans_and_cancels_a_shipment()
    {
        var (c, ws) = await As("logistics@southern.example");
        var overview = (await c.GetFromJsonAsync<LogisticsOverviewDto>($"/api/v1/workspaces/{ws}/logistics", Json))!;
        Assert.True(overview.CanDispatch);
        var network = (await c.GetFromJsonAsync<NetworkSnapshotDto>($"/api/v1/workspaces/{ws}/network", Json))!;
        var hub = network.Warehouses.Single(w => w.Kind == "Hub");
        var options = (await c.GetFromJsonAsync<DispatchOptionsDto>($"/api/v1/workspaces/{ws}/logistics/dispatch-options/{hub.Id}", Json))!;
        var truck = options.FreeVehicles.First();
        var lane = options.Lanes.First(l => !l.Closed);
        var dest = lane.OriginWarehouseId == hub.Id ? lane.DestinationWarehouseId : lane.OriginWarehouseId;
        var stock = options.Stock.Where(s => s.Dispatchable > 10).OrderBy(s => s.UnitVolumeM3).First();
        string Url(string p) => $"/api/v1/workspaces/{ws}{p}";
        object Body(int units, double depart = 2, Guid? vehicle = null) => new
        {
            originWarehouseId = hub.Id, destinationWarehouseId = dest, vehicleId = vehicle ?? truck.Id, departInHours = depart,
            lines = new[] { new { productId = stock.ProductId, units } },
        };
        try
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await c.PostAsJsonAsync(Url("/logistics/dispatches"), Body(stock.Dispatchable + 1))).StatusCode);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await c.PostAsJsonAsync(Url("/logistics/dispatches"), Body(5, depart: 72))).StatusCode);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await c.PostAsJsonAsync(Url("/logistics/dispatches"), Body(0))).StatusCode);

            var planned = await Ok<LogisticsShipmentDto>(await c.PostAsJsonAsync(Url("/logistics/dispatches"), Body(10)));
            Assert.Equal("Planned", planned.Status);
            Assert.Equal(10, planned.Units);
            Assert.True(planned.CanCancel);
            Assert.Equal(planned.PlannedDeparture.AddHours((double)lane.TransitHours), planned.Eta);

            // The truck is now reserved, and the planned units are no longer dispatchable.
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await c.PostAsJsonAsync(Url("/logistics/dispatches"), Body(1))).StatusCode);
            var after = (await c.GetFromJsonAsync<DispatchOptionsDto>(Url($"/logistics/dispatch-options/{hub.Id}"), Json))!;
            Assert.DoesNotContain(after.FreeVehicles, v => v.Id == truck.Id);
            Assert.Equal(stock.Dispatchable - 10, after.Stock.Single(s => s.ProductId == stock.ProductId).Dispatchable);

            var events = (await c.GetFromJsonAsync<List<SimulationEventDto>>(Url("/simulation/events?limit=50"), Json))!;
            Assert.Contains(events, e => e.Kind == "ShipmentPlanned" && e.Title.StartsWith(planned.Number));

            var cancelled = await Ok<LogisticsShipmentDto>(await c.PostAsync(Url($"/logistics/shipments/{planned.Id}/cancel"), null));
            Assert.Equal("Cancelled", cancelled.Status);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await c.PostAsync(Url($"/logistics/shipments/{planned.Id}/cancel"), null)).StatusCode);

            // Planned again, it departs on schedule through the engine.
            var second = await Ok<LogisticsShipmentDto>(await c.PostAsJsonAsync(Url("/logistics/dispatches"), Body(10, depart: 1)));
            await Step(c, ws, 120);
            var live = (await c.GetFromJsonAsync<LogisticsOverviewDto>(Url("/logistics"), Json))!;
            var moving = live.OpenShipments.Single(s => s.Id == second.Id);
            Assert.Equal("InTransit", moving.Status);
            Assert.False(moving.CanCancel);
        }
        finally { await Reset(ws); }
    }

    [Fact]
    public async Task Operations_data_is_isolated_between_workspaces()
    {
        var (c, ws) = await As("procurement@southern.example");
        var (other, otherWs) = await As("director@northwind.example");
        Assert.Empty((await other.GetFromJsonAsync<List<SupplierScorecardDto>>($"/api/v1/workspaces/{otherWs}/procurement/suppliers", Json))!);
        Assert.False((await other.GetAsync($"/api/v1/workspaces/{ws}/procurement/suppliers")).IsSuccessStatusCode); // not a member: 404

        var (row, hubId) = await HubRow(c, ws, "AUD-KP-LITE");
        try
        {
            var rfq = await Ok<RfqDetailDto>(await c.PostAsJsonAsync($"/api/v1/workspaces/{ws}/procurement/rfqs",
                new { productId = row.ProductId, warehouseId = hubId, units = 50, neededInDays = 10 }));
            Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/v1/workspaces/{otherWs}/procurement/rfqs/{rfq.Rfq.Id}")).StatusCode);
        }
        finally { await Reset(ws); }
    }
}
