using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Metaspatial.Contracts;
using Metaspatial.Contracts.Admin;
using Metaspatial.Contracts.Auth;
using Metaspatial.Contracts.Inventory;
using Metaspatial.Contracts.MasterData;
using Metaspatial.Contracts.Operations;
using Metaspatial.Contracts.Overview;

namespace Metaspatial.Tests.Api;

/// <summary>
/// Recorded operations in a live workspace: opening stock and sales history from CSV, sales, adjustments and counts, purchase
/// orders placed and received, shipments departed and delivered, and the KPIs and finance that follow from them.
/// </summary>
public class LiveOperationsTests(FreshInstallFactory app) : IClassFixture<FreshInstallFactory>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static async Task<T> Read<T>(HttpResponseMessage res, HttpStatusCode expected = HttpStatusCode.OK)
    {
        Assert.True(res.StatusCode == expected, $"{(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        return (await res.Content.ReadFromJsonAsync<T>(Json))!;
    }

    private static async Task Status(HttpResponseMessage res, HttpStatusCode expected, string? contains = null)
    {
        var body = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == expected, $"{(int)res.StatusCode}: {body}");
        if (contains is not null) Assert.Contains(contains, body);
    }

    private static Task<HttpResponseMessage> Import(HttpClient c, string path, string csv, bool dryRun = false) =>
        c.PostAsync($"{path}?dryRun={dryRun.ToString().ToLowerInvariant()}", new StringContent(csv, Encoding.UTF8, "text/csv"));

    private async Task<HttpClient> Member(HttpClient admin, Guid ws, string roleKey)
    {
        var roles = (await admin.GetFromJsonAsync<List<RoleDto>>($"/api/v1/workspaces/{ws}/admin/roles", Json))!;
        var email = $"{roleKey}-{Guid.NewGuid():N}@acme.test";
        var link = await Read<InvitationLinkDto>(await admin.PostAsJsonAsync($"/api/v1/workspaces/{ws}/admin/invitations",
            new InviteMemberRequest(email, $"{roleKey} person", roles.Single(r => r.Key == roleKey).Id)));
        var c = app.Client();
        await Read<MeResponse>(await c.PostAsJsonAsync("/api/v1/auth/invitations/accept",
            new AcceptInvitationRequest(link.LinkPath["/invite/".Length..], "Member-Pass-2026!")));
        return c;
    }

    private static async Task<InventoryRowDto> Position(HttpClient c, Guid ws, string site, string sku) =>
        (await c.GetFromJsonAsync<PagedResult<InventoryRowDto>>($"/api/v1/workspaces/{ws}/inventory?pageSize=200", Json))!.Items
        .Single(r => r.WarehouseCode == site && r.Sku == sku);

    [Fact]
    public async Task Recorded_operations_drive_stock_demand_orders_shipments_and_kpis()
    {
        var (admin, ws) = await app.AdminAsync();
        var m = $"/api/v1/workspaces/{ws}/master/imports";
        await Read<ImportResultDto>(await Import(admin, $"{m}/categories", "name\nTelevisions\n"));
        await Read<ImportResultDto>(await Import(admin, $"{m}/sites",
            "code,name,city,kind,latitude,longitude,capacity_m3\nCHN-HUB,Chennai Hub,Chennai,Hub,13.08,80.27,5000\nMDU-DC,Madurai DC,Madurai,Regional,9.93,78.12,1500\n"));
        await Read<ImportResultDto>(await Import(admin, $"{m}/lanes", "origin_code,destination_code,distance_km,transit_hours,toll_per_trip\nCHN-HUB,MDU-DC,460,9,900\n"));
        await Read<ImportResultDto>(await Import(admin, $"{m}/vehicles",
            "registration,type,capacity_m3,payload_kg,cost_per_km,home_site_code\nTN 01 AB 1,Truck20Ft,30,7000,40,CHN-HUB\n"));
        await Read<ImportResultDto>(await Import(admin, $"{m}/products",
            "sku,name,category,unit_cost,unit_price,unit_volume_m3\nTV-55,55in TV,Televisions,100,150,0.2\n"));
        await Read<ImportResultDto>(await Import(admin, $"{m}/suppliers", "code,name,city,categories,lead_time_days\nKNK,Konkan Imports,Mumbai,Televisions,5\n"));

        // The administrator manages master data but does not record stock.
        var inv = $"/api/v1/workspaces/{ws}/inventory";
        await Status(await admin.PostAsJsonAsync($"{inv}/movements", new { }), HttpStatusCode.Forbidden);

        var buyer = await Member(admin, ws, "procurement");
        var dispatcher = await Member(admin, ws, "logistics");
        var sites = (await buyer.GetFromJsonAsync<List<SiteDto>>($"/api/v1/workspaces/{ws}/master/sites", Json))!;
        var hub = sites.Single(s => s.Code == "CHN-HUB");
        var dc = sites.Single(s => s.Code == "MDU-DC");
        var product = (await buyer.GetFromJsonAsync<List<ProductMasterDto>>($"/api/v1/workspaces/{ws}/master/products", Json))!.Single();
        var supplier = (await buyer.GetFromJsonAsync<List<SupplierMasterDto>>($"/api/v1/workspaces/{ws}/master/suppliers", Json))!.Single();

        // Opening stock: a dry run saves nothing, an unknown SKU fails the whole file, then it imports.
        var check = await Read<ImportResultDto>(await Import(buyer, $"{inv}/imports/opening-stock", "site_code,sku,quantity\nCHN-HUB,TV-55,100\n", dryRun: true));
        Assert.False(check.Applied);
        var bad = await Read<ImportResultDto>(await Import(buyer, $"{inv}/imports/opening-stock", "site_code,sku,quantity\nCHN-HUB,TV-55,100\nCHN-HUB,NOPE,5\n"));
        Assert.Equal(3, Assert.Single(bad.Errors).Row);
        Assert.Empty((await buyer.GetFromJsonAsync<PagedResult<InventoryRowDto>>($"{inv}?pageSize=200", Json))!.Items);
        Assert.True((await Read<ImportResultDto>(await Import(buyer, $"{inv}/imports/opening-stock", "site_code,sku,quantity\nCHN-HUB,TV-55,100\n"))).Applied);
        Assert.Equal(100, (await Position(buyer, ws, "CHN-HUB", "TV-55")).OnHand);

        // Sales history sets the demand rate without moving stock: 56 units in the last 28 days = 2 a day.
        var ist = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(5.5));
        var history = $"site_code,sku,date,quantity\nCHN-HUB,TV-55,{ist.AddDays(-40):yyyy-MM-dd},999\nCHN-HUB,TV-55,{ist.AddDays(-10):yyyy-MM-dd},56\n";
        Assert.True((await Read<ImportResultDto>(await Import(buyer, $"{inv}/imports/sales-history", history))).Applied);
        var pos = await Position(buyer, ws, "CHN-HUB", "TV-55");
        Assert.Equal((100, 2m), (pos.OnHand, pos.AverageDailyDemand));
        Assert.Equal(50m, pos.DaysOfCover);

        // Sales reduce stock and raise demand; overselling, unexplained adjustments and future dates are refused.
        var sale = await Read<RecordedMovementDto>(await buyer.PostAsJsonAsync($"{inv}/movements", new RecordMovementRequest(hub.Id, product.Id, "Sale", 6, Reference: "INV-1")));
        Assert.Equal((-6, 94), (sale.Movement.Delta, sale.Position.OnHand));
        Assert.Equal(Math.Round(62m / 28, 3), sale.Position.AverageDailyDemand);
        await Status(await buyer.PostAsJsonAsync($"{inv}/movements", new RecordMovementRequest(hub.Id, product.Id, "Sale", 1000)), HttpStatusCode.UnprocessableEntity, "available");
        await Status(await buyer.PostAsJsonAsync($"{inv}/movements", new RecordMovementRequest(hub.Id, product.Id, "Adjustment", -4)), HttpStatusCode.UnprocessableEntity, "reason");
        await Status(await buyer.PostAsJsonAsync($"{inv}/movements", new RecordMovementRequest(hub.Id, product.Id, "Sale", 1, DateTimeOffset.UtcNow.AddDays(2))),
            HttpStatusCode.UnprocessableEntity, "future");
        await Status(await buyer.PostAsJsonAsync($"{inv}/movements", new RecordMovementRequest(hub.Id, product.Id, "TransferIn", 5)), HttpStatusCode.UnprocessableEntity);
        var adj = await Read<RecordedMovementDto>(await buyer.PostAsJsonAsync($"{inv}/movements", new RecordMovementRequest(hub.Id, product.Id, "Adjustment", -4, Note: "Damaged in handling")));
        Assert.Equal(90, adj.Position.OnHand);
        var count = await Read<RecordedMovementDto>(await buyer.PostAsJsonAsync($"{inv}/movements", new RecordMovementRequest(hub.Id, product.Id, "Count", 88)));
        Assert.Equal((88, -2, 88), (count.Movement.Quantity, count.Movement.Delta, count.Position.OnHand));

        // RFQs collect simulated quotes, so a live workspace places orders directly.
        var proc = $"/api/v1/workspaces/{ws}/procurement";
        await Status(await buyer.PostAsJsonAsync($"{proc}/rfqs", new CreateRfqRequest(product.Id, hub.Id, 10, 5)), HttpStatusCode.UnprocessableEntity, "purchase order");
        await Status(await buyer.PostAsJsonAsync($"{proc}/purchase-orders", new PlaceOrderRequest(hub.Id, product.Id, supplier.Id, 100_000, 100, 0, DateTimeOffset.UtcNow.AddDays(5))),
            HttpStatusCode.Forbidden, "approval limit");
        var po = await Read<PurchaseOrderDto>(await buyer.PostAsJsonAsync($"{proc}/purchase-orders",
            new PlaceOrderRequest(hub.Id, product.Id, supplier.Id, 50, 100, 250, DateTimeOffset.UtcNow.AddDays(5))));
        Assert.Equal(("Open", "Manual", 5250m, true, true), (po.Status, po.Source, po.TotalCost, po.CanReceive, po.CanCancel));
        po = await Read<PurchaseOrderDto>(await buyer.PostAsJsonAsync($"{proc}/purchase-orders/{po.Id}/receive", new ReceiveOrderRequest()));
        Assert.Equal("Received", po.Status);
        await Status(await buyer.PostAsJsonAsync($"{proc}/purchase-orders/{po.Id}/receive", new ReceiveOrderRequest()), HttpStatusCode.UnprocessableEntity, "already");
        Assert.Equal(138, (await Position(buyer, ws, "CHN-HUB", "TV-55")).OnHand);
        var cancelled = await Read<PurchaseOrderDto>(await buyer.PostAsJsonAsync($"{proc}/purchase-orders",
            new PlaceOrderRequest(hub.Id, product.Id, null, 10, 100, 0, DateTimeOffset.UtcNow.AddDays(3))));
        cancelled = await Read<PurchaseOrderDto>(await buyer.PostAsync($"{proc}/purchase-orders/{cancelled.Id}/cancel", null));
        Assert.Equal("Cancelled", cancelled.Status);
        await Status(await buyer.PostAsJsonAsync($"{proc}/purchase-orders/{cancelled.Id}/receive", new ReceiveOrderRequest()), HttpStatusCode.UnprocessableEntity, "cancelled");

        // A shipment: planned, departed (transfer out of the hub) and delivered (transfer in at the DC).
        var log = $"/api/v1/workspaces/{ws}/logistics";
        var options = (await dispatcher.GetFromJsonAsync<DispatchOptionsDto>($"{log}/dispatch-options/{hub.Id}", Json))!;
        var truck = Assert.Single(options.FreeVehicles);
        var shipment = await Read<LogisticsShipmentDto>(await dispatcher.PostAsJsonAsync($"{log}/dispatches",
            new DispatchRequest(hub.Id, dc.Id, truck.Id, 0, [new DispatchLineDto(product.Id, 30)])));
        Assert.True(shipment.CanDepart && !shipment.CanDeliver);
        await Status(await dispatcher.PostAsync($"{log}/shipments/{shipment.Id}/deliver", null), HttpStatusCode.UnprocessableEntity);
        shipment = await Read<LogisticsShipmentDto>(await dispatcher.PostAsync($"{log}/shipments/{shipment.Id}/depart", null));
        Assert.Equal("InTransit", shipment.Status);
        Assert.Equal(108, (await Position(buyer, ws, "CHN-HUB", "TV-55")).OnHand);
        var overview = (await buyer.GetFromJsonAsync<OverviewDto>($"/api/v1/workspaces/{ws}/overview", Json))!;
        Assert.Equal(1m, overview.Kpis.Single(k => k.Key == "fleet-utilization").Value);
        shipment = await Read<LogisticsShipmentDto>(await dispatcher.PostAsync($"{log}/shipments/{shipment.Id}/deliver", null));
        Assert.Equal("Delivered", shipment.Status);
        Assert.Equal(30, (await Position(buyer, ws, "MDU-DC", "TV-55")).OnHand);
        var fleet = (await dispatcher.GetFromJsonAsync<LogisticsOverviewDto>(log, Json))!;
        Assert.True(fleet.IsLive);
        Assert.Equal(("Available", "MDU-DC"), (fleet.Vehicles.Single().Status, fleet.Vehicles.Single().LocationCode));

        // The ledger has every entry, with who recorded it and what produced it.
        var ledger = (await buyer.GetFromJsonAsync<PagedResult<StockMovementDto>>($"{inv}/movements?pageSize=100", Json))!;
        Assert.Equal(["Adjustment", "Count", "Opening", "Receipt", "Sale", "TransferIn", "TransferOut"], ledger.Items.Select(i => i.Kind).Distinct().Order());
        Assert.Equal(2, ledger.Items.Count(i => i.SourceType == "SalesHistory"));
        Assert.Contains(ledger.Items, i => i.Kind == "Receipt" && i.SourceType == "PurchaseOrder" && i.Reference == po.Number);
        Assert.Equal(2, ledger.Items.Count(i => i.SourceType == "Shipment"));
        var hubOnly = (await buyer.GetFromJsonAsync<PagedResult<StockMovementDto>>($"{inv}/movements?warehouseId={dc.Id}", Json))!;
        Assert.Equal("TransferIn", Assert.Single(hubOnly.Items).Kind);

        // Finance reads the same records: the received order (the cancelled one is excluded) and the one trip.
        var finance = (await admin.GetAsync($"/api/v1/workspaces/{ws}/finance/summary")).StatusCode;
        Assert.Equal(HttpStatusCode.Forbidden, finance);
        var director = await Member(admin, ws, "director");
        var money = (await director.GetFromJsonAsync<FinanceSummaryDto>($"/api/v1/workspaces/{ws}/finance/summary", Json))!;
        Assert.Equal((5000m, 250m), (money.Kpis.ProcurementSpend, money.Kpis.InboundFreight));
        Assert.Equal(460 * 40 + 900, money.Kpis.TransportCost);
        Assert.Equal(138 * 100, money.Kpis.InventoryValue);
        Assert.Contains("recorded", money.Assumptions[0]);
    }
}
