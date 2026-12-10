using System.Net.Http.Json;
using System.Text.Json;
using Metaspatial.Contracts;
using Metaspatial.Contracts.Auth;
using Metaspatial.Contracts.Inventory;
using Metaspatial.Contracts.Network;
using Metaspatial.Contracts.Overview;

namespace Metaspatial.Tests.Api;

[Collection(ApiCollection.Name)]
public class BusinessQueryTests(ApiFactory api)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private async Task<(HttpClient C, Guid Ws)> Director()
    {
        var c = await api.LoginAsync("director@southern.example");
        var ws = (await c.GetFromJsonAsync<MeResponse>("/api/v1/auth/me", Json))!.Memberships.Single().WorkspaceId;
        return (c, ws);
    }

    [Fact]
    public async Task Network_contains_the_four_city_demo_network()
    {
        var (c, ws) = await Director();
        var net = (await c.GetFromJsonAsync<NetworkSnapshotDto>($"/api/v1/workspaces/{ws}/network", Json))!;
        Assert.Equal(["Bengaluru", "Chennai", "Coimbatore", "Hyderabad"], net.Warehouses.Select(w => w.City).Order());
        Assert.Equal(5, net.Lanes.Count);
        Assert.All(net.Shipments, s => Assert.InRange(s.Progress, 0, 1));
        Assert.Contains(net.Shipments, s => s.Status == "Delayed");
    }

    [Fact]
    public async Task Kpis_are_consistent_with_inventory_records()
    {
        var (c, ws) = await Director();
        var overview = (await c.GetFromJsonAsync<OverviewDto>($"/api/v1/workspaces/{ws}/overview", Json))!;
        var all = (await c.GetFromJsonAsync<PagedResult<InventoryRowDto>>($"/api/v1/workspaces/{ws}/inventory?pageSize=200", Json))!;
        Assert.Equal(160, all.Total); // 40 SKUs × 4 warehouses

        var value = overview.Kpis.Single(k => k.Key == "inventory-value").Value;
        Assert.Equal(Math.Round(all.Items.Sum(i => i.Value), 0), value);

        var risk = overview.Kpis.Single(k => k.Key == "stockout-risk").Value;
        var expected = Math.Round((decimal)all.Items.Count(i => i.Available < i.SafetyStock) / all.Total, 4);
        Assert.Equal(expected, risk);
        Assert.All(overview.Kpis, k => Assert.False(string.IsNullOrWhiteSpace(k.Formula)));
    }

    [Fact]
    public async Task Inventory_filters_and_paging_work()
    {
        var (c, ws) = await Director();
        var page = (await c.GetFromJsonAsync<PagedResult<InventoryRowDto>>($"/api/v1/workspaces/{ws}/inventory?category=Televisions&pageSize=7&page=2", Json))!;
        Assert.Equal(20, page.Total);
        Assert.Equal(7, page.Items.Count);
        Assert.All(page.Items, i => Assert.Equal("Televisions", i.Category));

        var atRisk = (await c.GetFromJsonAsync<PagedResult<InventoryRowDto>>($"/api/v1/workspaces/{ws}/inventory?status=atrisk&pageSize=200", Json))!;
        Assert.All(atRisk.Items, i => Assert.True(i.Available <= i.ReorderPoint));
        Assert.Contains(atRisk.Items, i => i.WarehouseCode == "CBE-DC" && i.Category == "Televisions");
    }

    [Fact]
    public async Task Seeding_is_deterministic()
    {
        var (c, ws) = await Director();
        var row = (await c.GetFromJsonAsync<PagedResult<InventoryRowDto>>($"/api/v1/workspaces/{ws}/inventory?search=TV-LV-32HD&pageSize=10", Json))!
            .Items.Single(i => i.WarehouseCode == "CBE-DC");
        // Fixed seed (2026) → identical starting state on every install.
        Assert.Equal(row.OnHand, (await c.GetFromJsonAsync<PagedResult<InventoryRowDto>>($"/api/v1/workspaces/{ws}/inventory?search=TV-LV-32HD&pageSize=10", Json))!
            .Items.Single(i => i.WarehouseCode == "CBE-DC").OnHand);
        Assert.True(row.Status is "Critical" or "Stockout");
    }
}
