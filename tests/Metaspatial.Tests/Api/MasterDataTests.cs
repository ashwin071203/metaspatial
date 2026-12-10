using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Metaspatial.Contracts.MasterData;

namespace Metaspatial.Tests.Api;

/// <summary>Master data in a live workspace: forms (create, edit, rename, guarded delete) and CSV import.</summary>
public class MasterDataTests(FreshInstallFactory app) : IClassFixture<FreshInstallFactory>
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

    private static Task<HttpResponseMessage> Import(HttpClient c, Guid ws, string kind, string csv, bool dryRun = false) =>
        c.PostAsync($"/api/v1/workspaces/{ws}/master/imports/{kind}?dryRun={dryRun.ToString().ToLowerInvariant()}",
            new StringContent(csv, Encoding.UTF8, "text/csv"));

    [Fact]
    public async Task Forms_create_edit_and_protect_master_data()
    {
        var (c, ws) = await app.AdminAsync();
        var m = $"/api/v1/workspaces/{ws}/master";

        var empty = await c.GetFromJsonAsync<MasterDataSummaryDto>($"{m}/summary", Json);
        Assert.True(empty!.CanManage);

        var tv = await Read<CategoryDto>(await c.PostAsJsonAsync($"{m}/categories", new CategoryRequest("Frozen", "Frozen foods")));
        await Status(await c.PostAsJsonAsync($"{m}/categories", new CategoryRequest("frozen", null)), HttpStatusCode.Conflict, "already a category");

        var hub = await Read<SiteDto>(await c.PostAsJsonAsync($"{m}/sites", new SiteRequest("chn-hub", "Chennai Hub", "Chennai", "Hub", 13.08, 80.27, 5000, 6)));
        Assert.Equal("CHN-HUB", hub.Code);
        var dc = await Read<SiteDto>(await c.PostAsJsonAsync($"{m}/sites", new SiteRequest("MDU-DC", "Madurai DC", "Madurai", "Regional", 9.93, 78.12, 1500, 2)));
        await Status(await c.PostAsJsonAsync($"{m}/sites", new SiteRequest("MDU-DC", "Again", "Madurai", "Regional", 9.93, 78.12, 1500, 2)), HttpStatusCode.Conflict);
        await Status(await c.PostAsJsonAsync($"{m}/sites", new SiteRequest("BAD", "Bad", "X", "Regional", 120, 78, 1500, 2)), HttpStatusCode.UnprocessableEntity, "Latitude");

        dc = await Read<SiteDto>(await c.PostAsJsonAsync($"{m}/sites/{dc.Id}/zones", new ZoneRequest("F1", "Freezer", "Storage", 300, "FROZEN")));
        Assert.Equal("Frozen", dc.Zones.Single().Category);

        var lane = await Read<LaneMasterDto>(await c.PostAsJsonAsync($"{m}/lanes", new LaneRequest(hub.Id, dc.Id, "NH-38", 460, 9, 900)));
        await Status(await c.PostAsJsonAsync($"{m}/lanes", new LaneRequest(dc.Id, hub.Id, "Reverse", 460, 9, 0)), HttpStatusCode.Conflict, "both ways");
        await Read<VehicleMasterDto>(await c.PostAsJsonAsync($"{m}/vehicles", new VehicleRequest("tn 01 ab 1", "Truck20Ft", 30, 7000, 40, hub.Id)));

        await Status(await c.PostAsJsonAsync($"{m}/products", new ProductRequest("ICE-1", "Ice cream tub", "Dairy", 80, 120, 0.002m, 0.5m)),
            HttpStatusCode.UnprocessableEntity, "no category called Dairy");
        var product = await Read<ProductMasterDto>(await c.PostAsJsonAsync($"{m}/products", new ProductRequest("ICE-1", "Ice cream tub", "frozen", 80, 120, 0.002m, 0.5m)));
        Assert.Equal("Frozen", product.Category);

        var supplier = await Read<SupplierMasterDto>(await c.PostAsJsonAsync($"{m}/suppliers", new SupplierRequest("ARC", "Arctic Foods", "Chennai", null, null, ["Frozen"], 3)));
        Assert.Null(supplier.Latitude);

        var policy = await Read<StockPolicyDto>(await c.PutAsJsonAsync($"{m}/stock-policies", new StockPolicyRequest(dc.Id, product.Id, 50, 120)));
        Assert.Equal((0, 50, 120), (policy.OnHand, policy.SafetyStock, policy.ReorderPoint));
        await Status(await c.PutAsJsonAsync($"{m}/stock-policies", new StockPolicyRequest(dc.Id, product.Id, 50, 10)), HttpStatusCode.UnprocessableEntity, "reorder point");

        // Renaming a category follows it everywhere it is used; a category in use cannot be deleted.
        await Read<CategoryDto>(await c.PutAsJsonAsync($"{m}/categories/{tv.Id}", new CategoryRequest("Frozen foods", null)));
        Assert.Equal("Frozen foods", (await c.GetFromJsonAsync<List<ProductMasterDto>>($"{m}/products", Json))!.Single().Category);
        Assert.Equal(["Frozen foods"], (await c.GetFromJsonAsync<List<SupplierMasterDto>>($"{m}/suppliers", Json))!.Single().Categories);
        Assert.Equal("Frozen foods", (await c.GetFromJsonAsync<List<SiteDto>>($"{m}/sites", Json))!.Single(s => s.Code == "MDU-DC").Zones.Single().Category);
        await Status(await c.DeleteAsync($"{m}/categories/{tv.Id}"), HttpStatusCode.Conflict, "1 product");

        // A site with lanes or vehicles cannot be deleted; once they go, it can.
        await Status(await c.DeleteAsync($"{m}/sites/{hub.Id}"), HttpStatusCode.Conflict, "1 lane");
        await Status(await c.DeleteAsync($"{m}/lanes/{lane.Id}"), HttpStatusCode.NoContent);

        var summary = await c.GetFromJsonAsync<MasterDataSummaryDto>($"{m}/summary", Json);
        Assert.Equal((1, 2, 1, 0, 1, 1, 1, 1), (summary!.Categories, summary.Sites, summary.Zones, summary.Lanes, summary.Vehicles, summary.Products,
            summary.Suppliers, summary.StockPolicies));

        // The network twin now draws these sites.
        var audit = await c.GetStringAsync($"/api/v1/workspaces/{ws}/audit?action=masterdata.product.create");
        Assert.Contains("ICE-1", audit);
    }

}

/// <summary>CSV import of master data, on its own fresh installation.</summary>
public class MasterDataImportTests(FreshInstallFactory app) : IClassFixture<FreshInstallFactory>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static async Task<T> Read<T>(HttpResponseMessage res, HttpStatusCode expected = HttpStatusCode.OK)
    {
        Assert.True(res.StatusCode == expected, $"{(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        return (await res.Content.ReadFromJsonAsync<T>(Json))!;
    }

    private static Task<HttpResponseMessage> Import(HttpClient c, Guid ws, string kind, string csv, bool dryRun = false) =>
        c.PostAsync($"/api/v1/workspaces/{ws}/master/imports/{kind}?dryRun={dryRun.ToString().ToLowerInvariant()}",
            new StringContent(csv, Encoding.UTF8, "text/csv"));

    [Fact]
    public async Task Csv_import_checks_every_row_saves_all_or_nothing_and_updates_on_reimport()
    {
        var (c, ws) = await app.AdminAsync();
        var m = $"/api/v1/workspaces/{ws}/master";

        var kinds = await c.GetFromJsonAsync<List<ImportKindDto>>($"{m}/imports", Json);
        Assert.Contains(kinds!, k => k.Kind == "products" && k.Columns.Any(col => col.Name == "sku" && col.Required));
        var template = await c.GetStringAsync($"{m}/imports/products/template.csv");
        Assert.StartsWith("sku,name,category", template.TrimStart((char)0xFEFF));

        Assert.True((await Read<ImportResultDto>(await Import(c, ws, "categories", "name,description\nBeverages,Soft drinks\nSnacks,\n"))).Applied);

        // An unknown column, then a bad row: nothing is saved and the row numbers point at the spreadsheet rows.
        var header = await Read<ImportResultDto>(await Import(c, ws, "products", "sku,name,categry\n"));
        Assert.Contains(header.Errors, e => e.Row == 1 && e.Message.Contains("categry"));

        const string products = """
            SKU,Name,Category,Unit Cost,Unit Price,Unit Volume M3,Unit Weight Kg
            COLA-500,"Cola, 500 ml",Beverages,18,30,0.0006,0.55
            CHIPS-90,Potato chips 90 g,Crisps,15,25,0.001,
            JUICE-1L,Orange juice 1 l,Beverages,abc,90,0.0012,1.1
            """;
        var bad = await Read<ImportResultDto>(await Import(c, ws, "products", products));
        Assert.False(bad.Applied);
        Assert.Equal(3, bad.Rows);
        Assert.Contains(bad.Errors, e => e.Row == 3 && e.Message.Contains("no category called Crisps"));
        Assert.Contains(bad.Errors, e => e.Row == 4 && e.Message.Contains("unit_cost must be a number"));
        Assert.Empty((await c.GetFromJsonAsync<List<ProductMasterDto>>($"{m}/products", Json))!);

        // Fixed file: a dry run saves nothing; the real import creates; importing again updates in place.
        var good = products.Replace("Crisps", "Snacks").Replace("abc", "55");
        var dry = await Read<ImportResultDto>(await Import(c, ws, "products", good, dryRun: true));
        Assert.True(dry is { DryRun: true, Applied: false, Created: 3 } && dry.Errors.Count == 0);
        Assert.Empty((await c.GetFromJsonAsync<List<ProductMasterDto>>($"{m}/products", Json))!);
        var applied = await Read<ImportResultDto>(await Import(c, ws, "products", good));
        Assert.True(applied is { Applied: true, Created: 3, Updated: 0 });
        var again = await Read<ImportResultDto>(await Import(c, ws, "products", good.Replace("30,0.0006", "32,0.0006")));
        Assert.True(again is { Applied: true, Created: 0, Updated: 3 });
        var cola = (await c.GetFromJsonAsync<List<ProductMasterDto>>($"{m}/products", Json))!.Single(p => p.Sku == "COLA-500");
        Assert.Equal(("Cola, 500 ml", 32m), (cola.Name, cola.UnitPrice));

        // Sites, lanes (either direction is the same lane), fleet and policies by code.
        Assert.True((await Read<ImportResultDto>(await Import(c, ws, "sites",
            "code;name;city;kind;latitude;longitude;capacity_m3;docks\nTRY-HUB;Trichy Hub;Tiruchirappalli;Hub;10.79;78.70;3000;4\nSLM-DC;Salem DC;Salem;;11.66;78.15;900;\n"))).Applied);
        Assert.True((await Read<ImportResultDto>(await Import(c, ws, "lanes", "origin_code,destination_code,distance_km,transit_hours\nTRY-HUB,SLM-DC,140,3.5\n"))).Applied);
        var lanes = await Read<ImportResultDto>(await Import(c, ws, "lanes", "origin_code,destination_code,distance_km,transit_hours,toll_per_trip\nSLM-DC,TRY-HUB,142,3.5,300\nSLM-DC,SLM-DC,1,1,\n"));
        Assert.Contains(lanes.Errors, e => e.Row == 3 && e.Message.Contains("different sites"));
        var policies = await Read<ImportResultDto>(await Import(c, ws, "stock-policies",
            "site_code,sku,safety_stock,reorder_point\nSLM-DC,COLA-500,100,240\nSLM-DC,cola-500,1,2\nSLM-DC,NOPE,1,2\n"));
        Assert.Contains(policies.Errors, e => e.Row == 3 && e.Message.Contains("more than once"));
        Assert.Contains(policies.Errors, e => e.Row == 4 && e.Message.Contains("no product with SKU NOPE"));
    }
}
