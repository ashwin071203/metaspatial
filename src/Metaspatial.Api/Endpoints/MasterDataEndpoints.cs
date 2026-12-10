using System.Text;
using Metaspatial.Api.Security;
using Metaspatial.Application.MasterData;
using Metaspatial.Contracts.MasterData;
using Metaspatial.Domain.Access;
using Metaspatial.Domain.Common;

namespace Metaspatial.Api.Endpoints;

/// <summary>Master data (reading needs network.read; changing and importing need masterdata.manage).</summary>
public static class MasterDataEndpoints
{
    public static void MapMasterDataEndpoints(this RouteGroupBuilder ws)
    {
        var m = ws.MapGroup("/master").WithTags("Master data");
        var read = Permissions.NetworkRead;
        var manage = Permissions.MasterDataManage;

        m.MapGet("/summary", (MasterDataService s, CancellationToken ct) => s.SummaryAsync(ct)).RequirePermission(read).Produces<MasterDataSummaryDto>();

        m.MapGet("/categories", (MasterDataService s, CancellationToken ct) => s.CategoriesAsync(ct)).RequirePermission(read).Produces<IReadOnlyList<CategoryDto>>();
        m.MapPost("/categories", (CategoryRequest r, MasterDataService s, CancellationToken ct) => s.CreateCategoryAsync(r, ct)).RequirePermission(manage).Produces<CategoryDto>();
        m.MapPut("/categories/{id:guid}", (Guid id, CategoryRequest r, MasterDataService s, CancellationToken ct) => s.UpdateCategoryAsync(id, r, ct))
            .RequirePermission(manage).Produces<CategoryDto>();
        m.MapDelete("/categories/{id:guid}", async (Guid id, MasterDataService s, CancellationToken ct) => { await s.DeleteCategoryAsync(id, ct); return Results.NoContent(); })
            .RequirePermission(manage);

        m.MapGet("/sites", (MasterDataService s, CancellationToken ct) => s.SitesAsync(ct)).RequirePermission(read).Produces<IReadOnlyList<SiteDto>>();
        m.MapPost("/sites", (SiteRequest r, MasterDataService s, CancellationToken ct) => s.CreateSiteAsync(r, ct)).RequirePermission(manage).Produces<SiteDto>();
        m.MapPut("/sites/{id:guid}", (Guid id, SiteRequest r, MasterDataService s, CancellationToken ct) => s.UpdateSiteAsync(id, r, ct)).RequirePermission(manage).Produces<SiteDto>();
        m.MapDelete("/sites/{id:guid}", async (Guid id, MasterDataService s, CancellationToken ct) => { await s.DeleteSiteAsync(id, ct); return Results.NoContent(); })
            .RequirePermission(manage);
        m.MapPost("/sites/{id:guid}/zones", (Guid id, ZoneRequest r, MasterDataService s, CancellationToken ct) => s.AddZoneAsync(id, r, ct))
            .RequirePermission(manage).Produces<SiteDto>();
        m.MapPut("/sites/{id:guid}/zones/{zoneId:guid}", (Guid id, Guid zoneId, ZoneRequest r, MasterDataService s, CancellationToken ct) => s.UpdateZoneAsync(id, zoneId, r, ct))
            .RequirePermission(manage).Produces<SiteDto>();
        m.MapDelete("/sites/{id:guid}/zones/{zoneId:guid}", (Guid id, Guid zoneId, MasterDataService s, CancellationToken ct) => s.DeleteZoneAsync(id, zoneId, ct))
            .RequirePermission(manage).Produces<SiteDto>();

        m.MapGet("/lanes", (MasterDataService s, CancellationToken ct) => s.LanesAsync(ct)).RequirePermission(read).Produces<IReadOnlyList<LaneMasterDto>>();
        m.MapPost("/lanes", (LaneRequest r, MasterDataService s, CancellationToken ct) => s.CreateLaneAsync(r, ct)).RequirePermission(manage).Produces<LaneMasterDto>();
        m.MapPut("/lanes/{id:guid}", (Guid id, LaneRequest r, MasterDataService s, CancellationToken ct) => s.UpdateLaneAsync(id, r, ct)).RequirePermission(manage).Produces<LaneMasterDto>();
        m.MapDelete("/lanes/{id:guid}", async (Guid id, MasterDataService s, CancellationToken ct) => { await s.DeleteLaneAsync(id, ct); return Results.NoContent(); })
            .RequirePermission(manage);

        m.MapGet("/vehicles", (MasterDataService s, CancellationToken ct) => s.VehiclesAsync(ct)).RequirePermission(read).Produces<IReadOnlyList<VehicleMasterDto>>();
        m.MapPost("/vehicles", (VehicleRequest r, MasterDataService s, CancellationToken ct) => s.CreateVehicleAsync(r, ct)).RequirePermission(manage).Produces<VehicleMasterDto>();
        m.MapPut("/vehicles/{id:guid}", (Guid id, VehicleRequest r, MasterDataService s, CancellationToken ct) => s.UpdateVehicleAsync(id, r, ct))
            .RequirePermission(manage).Produces<VehicleMasterDto>();
        m.MapDelete("/vehicles/{id:guid}", async (Guid id, MasterDataService s, CancellationToken ct) => { await s.DeleteVehicleAsync(id, ct); return Results.NoContent(); })
            .RequirePermission(manage);

        m.MapGet("/products", (MasterDataService s, CancellationToken ct) => s.ProductsAsync(ct)).RequirePermission(read).Produces<IReadOnlyList<ProductMasterDto>>();
        m.MapPost("/products", (ProductRequest r, MasterDataService s, CancellationToken ct) => s.CreateProductAsync(r, ct)).RequirePermission(manage).Produces<ProductMasterDto>();
        m.MapPut("/products/{id:guid}", (Guid id, ProductRequest r, MasterDataService s, CancellationToken ct) => s.UpdateProductAsync(id, r, ct))
            .RequirePermission(manage).Produces<ProductMasterDto>();
        m.MapDelete("/products/{id:guid}", async (Guid id, MasterDataService s, CancellationToken ct) => { await s.DeleteProductAsync(id, ct); return Results.NoContent(); })
            .RequirePermission(manage);

        m.MapGet("/suppliers", (MasterDataService s, CancellationToken ct) => s.SuppliersAsync(ct)).RequirePermission(read).Produces<IReadOnlyList<SupplierMasterDto>>();
        m.MapPost("/suppliers", (SupplierRequest r, MasterDataService s, CancellationToken ct) => s.CreateSupplierAsync(r, ct)).RequirePermission(manage).Produces<SupplierMasterDto>();
        m.MapPut("/suppliers/{id:guid}", (Guid id, SupplierRequest r, MasterDataService s, CancellationToken ct) => s.UpdateSupplierAsync(id, r, ct))
            .RequirePermission(manage).Produces<SupplierMasterDto>();
        m.MapDelete("/suppliers/{id:guid}", async (Guid id, MasterDataService s, CancellationToken ct) => { await s.DeleteSupplierAsync(id, ct); return Results.NoContent(); })
            .RequirePermission(manage);

        m.MapGet("/stock-policies", (Guid? warehouseId, MasterDataService s, CancellationToken ct) => s.StockPoliciesAsync(warehouseId, ct))
            .RequirePermission(read).Produces<IReadOnlyList<StockPolicyDto>>();
        m.MapPut("/stock-policies", (StockPolicyRequest r, MasterDataService s, CancellationToken ct) => s.SetStockPolicyAsync(r, ct))
            .RequirePermission(manage).Produces<StockPolicyDto>();

        m.MapGet("/imports", () => MasterDataImporter.Definitions.Select(d => d.ToDto()).ToList()).RequirePermission(read).Produces<List<ImportKindDto>>();
        m.MapGet("/imports/{kind}/template.csv", (string kind) =>
                MasterDataImporter.Find(kind) is { } def ? CsvFile($"{kind}-template.csv", def.Template()) : Results.NotFound())
            .RequirePermission(read);
        m.MapPost("/imports/{kind}", async (string kind, bool? dryRun, HttpRequest request, MasterDataImporter importer, CancellationToken ct) =>
                await importer.ImportAsync(kind, await ReadCsvAsync(request, ct), dryRun ?? false, ct))
            .RequirePermission(manage).Accepts<string>("text/csv").Produces<ImportResultDto>();
    }

    /// <summary>Reads an uploaded CSV body (text/csv or text/plain), refusing anything over the size limit.</summary>
    public static async Task<string> ReadCsvAsync(HttpRequest request, CancellationToken ct)
    {
        if (request.ContentLength > Csv.MaxBytes) throw new DomainException($"The file is larger than {Csv.MaxBytes / 1024 / 1024} MB; split it into smaller files.");
        using var reader = new StreamReader(request.Body, Encoding.UTF8);
        var buffer = new char[Csv.MaxBytes + 1];
        var read = 0;
        int n;
        while (read < buffer.Length && (n = await reader.ReadAsync(buffer.AsMemory(read), ct)) > 0) read += n;
        if (read > Csv.MaxBytes) throw new DomainException($"The file is larger than {Csv.MaxBytes / 1024 / 1024} MB; split it into smaller files.");
        return new string(buffer, 0, read);
    }

    public static IResult CsvFile(string name, string csv) =>
        Results.File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(csv)).ToArray(), "text/csv", name);
}
