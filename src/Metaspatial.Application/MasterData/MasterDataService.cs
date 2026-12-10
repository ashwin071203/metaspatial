using Metaspatial.Application.Abstractions;
using Metaspatial.Application.Access;
using Metaspatial.Contracts.MasterData;
using Metaspatial.Domain.Access;
using Metaspatial.Domain.Audit;
using Metaspatial.Domain.Common;
using Metaspatial.Domain.Inventory;
using Metaspatial.Domain.Logistics;
using Metaspatial.Domain.Network;
using Metaspatial.Domain.Procurement;
using Microsoft.EntityFrameworkCore;

namespace Metaspatial.Application.MasterData;

/// <summary>
/// Categories, sites and zones, lanes, fleet, products, suppliers and stock policies: entered through forms or imported from
/// CSV (see <see cref="MasterDataImporter"/>). Identifiers (codes, SKUs, registrations) are fixed once created. A record that
/// other records or history refer to cannot be deleted; the error says what refers to it.
/// </summary>
public sealed class MasterDataService(IAppDbContext db, ITenantContext tenant, IAuditLog audit)
{
    public async Task<MasterDataSummaryDto> SummaryAsync(CancellationToken ct) => new(
        await db.Categories.CountAsync(ct), await db.Warehouses.CountAsync(ct), await db.WarehouseZones.CountAsync(z => db.Warehouses.Any(w => w.Id == z.WarehouseId), ct),
        await db.TransportLanes.CountAsync(ct), await db.Vehicles.CountAsync(ct), await db.Products.CountAsync(ct), await db.Suppliers.CountAsync(ct),
        await db.InventoryBalances.CountAsync(ct), tenant.HasPermission(Permissions.MasterDataManage));

    // ── Categories ──────────────────────────────────────────────────────────────────────────────────────

    public async Task<IReadOnlyList<CategoryDto>> CategoriesAsync(CancellationToken ct)
    {
        var categories = await db.Categories.AsNoTracking().OrderBy(c => c.Name).ToListAsync(ct);
        var products = await db.Products.AsNoTracking().GroupBy(p => p.Category).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        var suppliers = (await db.Suppliers.AsNoTracking().Select(s => s.Categories).ToListAsync(ct)).SelectMany(c => c).ToList();
        return categories.Select(c => new CategoryDto(c.Id, c.Name, c.Description, products.GetValueOrDefault(c.Name),
            suppliers.Count(s => s.Equals(c.Name, StringComparison.OrdinalIgnoreCase)))).ToList();
    }

    public async Task<CategoryDto> CreateCategoryAsync(CategoryRequest r, CancellationToken ct)
    {
        var category = new Category(tenant.RequireWorkspace(), r.Name, r.Description);
        if (await CategoryExistsAsync(category.Name, null, ct)) throw new ConflictException($"There is already a category called {category.Name}.");
        db.Categories.Add(category);
        audit.Record("masterdata.category.create", "Category", category.Id.ToString(), AuditOutcome.Success, after: new { category.Name });
        await db.SaveChangesAsync(ct);
        return new CategoryDto(category.Id, category.Name, category.Description, 0, 0);
    }

    /// <summary>Renaming a category renames it on every product, supplier range and storage zone that uses it.</summary>
    public async Task<CategoryDto> UpdateCategoryAsync(Guid id, CategoryRequest r, CancellationToken ct)
    {
        var category = await db.Categories.FirstOrDefaultAsync(c => c.Id == id, ct) ?? throw new NotFoundException("Category not found.");
        var old = category.Name;
        category.Update(r.Name, r.Description);
        if (!old.Equals(category.Name, StringComparison.Ordinal))
        {
            if (await CategoryExistsAsync(category.Name, id, ct)) throw new ConflictException($"There is already a category called {category.Name}.");
            foreach (var p in await db.Products.Where(p => p.Category == old).ToListAsync(ct)) p.SetCategory(category.Name);
            foreach (var s in (await db.Suppliers.ToListAsync(ct)).Where(s => s.Supplies(old))) s.RenameCategory(old, category.Name);
            foreach (var z in await db.WarehouseZones.Where(z => z.Category == old).ToListAsync(ct)) z.SetCategory(category.Name);
        }
        audit.Record("masterdata.category.update", "Category", id.ToString(), AuditOutcome.Success, before: new { Name = old }, after: new { category.Name });
        await db.SaveChangesAsync(ct);
        return (await CategoriesAsync(ct)).Single(c => c.Id == id);
    }

    public async Task DeleteCategoryAsync(Guid id, CancellationToken ct)
    {
        var category = await db.Categories.FirstOrDefaultAsync(c => c.Id == id, ct) ?? throw new NotFoundException("Category not found.");
        var products = await db.Products.CountAsync(p => p.Category == category.Name, ct);
        var suppliers = (await db.Suppliers.AsNoTracking().ToListAsync(ct)).Count(s => s.Supplies(category.Name));
        var zones = await db.WarehouseZones.CountAsync(z => z.Category == category.Name, ct);
        if (products + suppliers + zones > 0)
            throw new ConflictException($"{category.Name} is still used by {Describe((products, "product"), (suppliers, "supplier"), (zones, "storage zone"))}. Move them to another category first.");
        db.Categories.Remove(category);
        audit.Record("masterdata.category.delete", "Category", id.ToString(), AuditOutcome.Success, before: new { category.Name });
        await db.SaveChangesAsync(ct);
    }

    private Task<bool> CategoryExistsAsync(string name, Guid? except, CancellationToken ct)
    {
        var lower = name.ToLower();
        return db.Categories.AnyAsync(c => c.Name.ToLower() == lower && c.Id != except, ct);
    }

    /// <summary>The category as the workspace spells it; unknown names are an error that points to the Categories list.</summary>
    internal async Task<string> CategoryNameAsync(string? name, CancellationToken ct)
    {
        var wanted = (name ?? "").Trim();
        if (wanted.Length == 0) throw new DomainException("Choose a category.");
        var lower = wanted.ToLower();
        return await db.Categories.Where(c => c.Name.ToLower() == lower).Select(c => c.Name).FirstOrDefaultAsync(ct)
               ?? throw new DomainException($"There is no category called {wanted}. Add it under Categories first.");
    }

    // ── Sites and zones ─────────────────────────────────────────────────────────────────────────────────

    public async Task<IReadOnlyList<SiteDto>> SitesAsync(CancellationToken ct)
    {
        var sites = await db.Warehouses.AsNoTracking().Include(w => w.Zones).OrderBy(w => w.Code).ToListAsync(ct);
        var positions = await db.InventoryBalances.AsNoTracking().GroupBy(b => b.WarehouseId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        var vehicles = await db.Vehicles.AsNoTracking().GroupBy(v => v.HomeWarehouseId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        var lanes = await db.TransportLanes.AsNoTracking().Select(l => new { l.OriginWarehouseId, l.DestinationWarehouseId }).ToListAsync(ct);
        return sites.Select(w => ToDto(w, positions.GetValueOrDefault(w.Id), vehicles.GetValueOrDefault(w.Id),
            lanes.Count(l => l.OriginWarehouseId == w.Id || l.DestinationWarehouseId == w.Id))).ToList();
    }

    public async Task<SiteDto> CreateSiteAsync(SiteRequest r, CancellationToken ct)
    {
        var site = new Warehouse(tenant.RequireWorkspace(), r.Code, r.Name, r.City, ParseEnum<WarehouseKind>(r.Kind, "Site type"), r.Latitude, r.Longitude,
            r.CapacityM3, r.DockCount);
        if (await db.Warehouses.AnyAsync(w => w.Code == site.Code, ct)) throw new ConflictException($"There is already a site with code {site.Code}.");
        db.Warehouses.Add(site);
        audit.Record("masterdata.site.create", "Warehouse", site.Id.ToString(), AuditOutcome.Success, after: new { site.Code, site.Name });
        await db.SaveChangesAsync(ct);
        return ToDto(site, 0, 0, 0);
    }

    public async Task<SiteDto> UpdateSiteAsync(Guid id, SiteRequest r, CancellationToken ct)
    {
        var site = await db.Warehouses.Include(w => w.Zones).FirstOrDefaultAsync(w => w.Id == id, ct) ?? throw new NotFoundException("Site not found.");
        site.Update(r.Name, r.City, ParseEnum<WarehouseKind>(r.Kind, "Site type"), r.Latitude, r.Longitude, r.CapacityM3, r.DockCount);
        audit.Record("masterdata.site.update", "Warehouse", id.ToString(), AuditOutcome.Success, after: new { site.Code, site.Name });
        await db.SaveChangesAsync(ct);
        return (await SitesAsync(ct)).Single(s => s.Id == id);
    }

    public async Task DeleteSiteAsync(Guid id, CancellationToken ct)
    {
        var site = await db.Warehouses.FirstOrDefaultAsync(w => w.Id == id, ct) ?? throw new NotFoundException("Site not found.");
        var lanes = await db.TransportLanes.CountAsync(l => l.OriginWarehouseId == id || l.DestinationWarehouseId == id, ct);
        var vehicles = await db.Vehicles.CountAsync(v => v.HomeWarehouseId == id || v.CurrentWarehouseId == id, ct);
        var stocked = await db.InventoryBalances.CountAsync(b => b.WarehouseId == id && b.OnHand > 0, ct);
        var history = await db.Shipments.CountAsync(s => s.OriginWarehouseId == id || s.DestinationWarehouseId == id, ct)
                      + await db.SupplierOrders.CountAsync(o => o.WarehouseId == id, ct) + await db.StockMovements.CountAsync(m => m.WarehouseId == id, ct);
        if (lanes + vehicles + stocked + history > 0)
            throw new ConflictException($"{site.Code} cannot be deleted: it has {Describe((lanes, "lane"), (vehicles, "vehicle"), (stocked, "stocked product"), (history, "historical record"))}.");
        db.Warehouses.Remove(site);
        audit.Record("masterdata.site.delete", "Warehouse", id.ToString(), AuditOutcome.Success, before: new { site.Code, site.Name });
        await db.SaveChangesAsync(ct);
    }

    public async Task<SiteDto> AddZoneAsync(Guid siteId, ZoneRequest r, CancellationToken ct)
    {
        var site = await db.Warehouses.Include(w => w.Zones).FirstOrDefaultAsync(w => w.Id == siteId, ct) ?? throw new NotFoundException("Site not found.");
        var category = string.IsNullOrWhiteSpace(r.Category) ? null : await CategoryNameAsync(r.Category, ct);
        var zone = site.AddZone(r.Code, r.Name, ParseEnum<ZoneKind>(r.Kind, "Zone type"), r.CapacityM3, category);
        db.WarehouseZones.Add(zone);
        audit.Record("masterdata.zone.create", "WarehouseZone", zone.Id.ToString(), AuditOutcome.Success, after: new { site = site.Code, zone.Code });
        await db.SaveChangesAsync(ct);
        return (await SitesAsync(ct)).Single(s => s.Id == siteId);
    }

    public async Task<SiteDto> UpdateZoneAsync(Guid siteId, Guid zoneId, ZoneRequest r, CancellationToken ct)
    {
        var zone = await db.WarehouseZones.FirstOrDefaultAsync(z => z.Id == zoneId && z.WarehouseId == siteId, ct) ?? throw new NotFoundException("Zone not found.");
        if (!await db.Warehouses.AnyAsync(w => w.Id == siteId, ct)) throw new NotFoundException("Site not found.");
        var category = string.IsNullOrWhiteSpace(r.Category) ? null : await CategoryNameAsync(r.Category, ct);
        zone.Update(r.Name, ParseEnum<ZoneKind>(r.Kind, "Zone type"), r.CapacityM3, category);
        audit.Record("masterdata.zone.update", "WarehouseZone", zoneId.ToString(), AuditOutcome.Success, after: new { zone.Code, zone.Name });
        await db.SaveChangesAsync(ct);
        return (await SitesAsync(ct)).Single(s => s.Id == siteId);
    }

    public async Task<SiteDto> DeleteZoneAsync(Guid siteId, Guid zoneId, CancellationToken ct)
    {
        var site = await db.Warehouses.Include(w => w.Zones).FirstOrDefaultAsync(w => w.Id == siteId, ct) ?? throw new NotFoundException("Site not found.");
        var zone = site.Zones.FirstOrDefault(z => z.Id == zoneId) ?? throw new NotFoundException("Zone not found.");
        site.RemoveZone(zoneId);
        db.WarehouseZones.Remove(zone);
        audit.Record("masterdata.zone.delete", "WarehouseZone", zoneId.ToString(), AuditOutcome.Success, before: new { site = site.Code, zone.Code });
        await db.SaveChangesAsync(ct);
        return (await SitesAsync(ct)).Single(s => s.Id == siteId);
    }

    private static SiteDto ToDto(Warehouse w, int positions, int vehicles, int lanes) =>
        new(w.Id, w.Code, w.Name, w.City, w.Kind.ToString(), w.Latitude, w.Longitude, w.CapacityM3, w.DockCount,
            w.Zones.OrderBy(z => z.Code).Select(z => new ZoneMasterDto(z.Id, z.Code, z.Name, z.Kind.ToString(), z.CapacityM3, z.Category)).ToList(),
            positions, vehicles, lanes);

    // ── Lanes ───────────────────────────────────────────────────────────────────────────────────────────

    public async Task<IReadOnlyList<LaneMasterDto>> LanesAsync(CancellationToken ct)
    {
        var codes = await db.Warehouses.AsNoTracking().ToDictionaryAsync(w => w.Id, w => w.Code, ct);
        return (await db.TransportLanes.AsNoTracking().ToListAsync(ct))
            .Select(l => ToDto(l, codes)).OrderBy(l => l.OriginCode).ThenBy(l => l.DestinationCode).ToList();
    }

    public async Task<LaneMasterDto> CreateLaneAsync(LaneRequest r, CancellationToken ct)
    {
        var codes = await db.Warehouses.AsNoTracking().ToDictionaryAsync(w => w.Id, w => w.Code, ct);
        if (!codes.ContainsKey(r.OriginWarehouseId) || !codes.ContainsKey(r.DestinationWarehouseId)) throw new DomainException("Choose two sites of this workspace.");
        if (await db.TransportLanes.AnyAsync(l => (l.OriginWarehouseId == r.OriginWarehouseId && l.DestinationWarehouseId == r.DestinationWarehouseId)
                                                  || (l.OriginWarehouseId == r.DestinationWarehouseId && l.DestinationWarehouseId == r.OriginWarehouseId), ct))
            throw new ConflictException($"There is already a lane between {codes[r.OriginWarehouseId]} and {codes[r.DestinationWarehouseId]}. Lanes run both ways.");
        var lane = new TransportLane(tenant.RequireWorkspace(), r.OriginWarehouseId, r.DestinationWarehouseId, r.Corridor, r.DistanceKm, r.TransitHours, r.TollPerTrip);
        db.TransportLanes.Add(lane);
        audit.Record("masterdata.lane.create", "TransportLane", lane.Id.ToString(), AuditOutcome.Success,
            after: new { origin = codes[lane.OriginWarehouseId], destination = codes[lane.DestinationWarehouseId], lane.DistanceKm });
        await db.SaveChangesAsync(ct);
        return ToDto(lane, codes);
    }

    public async Task<LaneMasterDto> UpdateLaneAsync(Guid id, LaneRequest r, CancellationToken ct)
    {
        var lane = await db.TransportLanes.FirstOrDefaultAsync(l => l.Id == id, ct) ?? throw new NotFoundException("Lane not found.");
        lane.Update(r.Corridor, r.DistanceKm, r.TransitHours, r.TollPerTrip);
        audit.Record("masterdata.lane.update", "TransportLane", id.ToString(), AuditOutcome.Success, after: new { lane.Corridor, lane.DistanceKm, lane.TransitHours });
        await db.SaveChangesAsync(ct);
        return ToDto(lane, await db.Warehouses.AsNoTracking().ToDictionaryAsync(w => w.Id, w => w.Code, ct));
    }

    public async Task DeleteLaneAsync(Guid id, CancellationToken ct)
    {
        var lane = await db.TransportLanes.FirstOrDefaultAsync(l => l.Id == id, ct) ?? throw new NotFoundException("Lane not found.");
        var shipments = await db.Shipments.CountAsync(s => s.LaneId == id, ct);
        if (shipments > 0) throw new ConflictException($"{lane.Corridor} cannot be deleted: {Describe((shipments, "shipment"))} used it.");
        db.TransportLanes.Remove(lane);
        audit.Record("masterdata.lane.delete", "TransportLane", id.ToString(), AuditOutcome.Success, before: new { lane.Corridor });
        await db.SaveChangesAsync(ct);
    }

    private static LaneMasterDto ToDto(TransportLane l, IReadOnlyDictionary<Guid, string> codes) =>
        new(l.Id, l.OriginWarehouseId, codes.GetValueOrDefault(l.OriginWarehouseId, "?"), l.DestinationWarehouseId,
            codes.GetValueOrDefault(l.DestinationWarehouseId, "?"), l.Corridor, l.DistanceKm, l.TransitHours, l.TollPerTrip);

    // ── Vehicles ────────────────────────────────────────────────────────────────────────────────────────

    public async Task<IReadOnlyList<VehicleMasterDto>> VehiclesAsync(CancellationToken ct)
    {
        var codes = await db.Warehouses.AsNoTracking().ToDictionaryAsync(w => w.Id, w => w.Code, ct);
        return (await db.Vehicles.AsNoTracking().OrderBy(v => v.Registration).ToListAsync(ct)).Select(v => ToDto(v, codes)).ToList();
    }

    public async Task<VehicleMasterDto> CreateVehicleAsync(VehicleRequest r, CancellationToken ct)
    {
        var codes = await db.Warehouses.AsNoTracking().ToDictionaryAsync(w => w.Id, w => w.Code, ct);
        if (!codes.ContainsKey(r.HomeWarehouseId)) throw new DomainException("Choose the vehicle's home site.");
        var vehicle = new Vehicle(tenant.RequireWorkspace(), r.Registration, ParseEnum<VehicleType>(r.Type, "Vehicle type"), r.CapacityM3, r.CapacityKg,
            r.CostPerKm, r.HomeWarehouseId);
        if (await db.Vehicles.AnyAsync(v => v.Registration == vehicle.Registration, ct))
            throw new ConflictException($"There is already a vehicle registered {vehicle.Registration}.");
        db.Vehicles.Add(vehicle);
        audit.Record("masterdata.vehicle.create", "Vehicle", vehicle.Id.ToString(), AuditOutcome.Success, after: new { vehicle.Registration, home = codes[r.HomeWarehouseId] });
        await db.SaveChangesAsync(ct);
        return ToDto(vehicle, codes);
    }

    public async Task<VehicleMasterDto> UpdateVehicleAsync(Guid id, VehicleRequest r, CancellationToken ct)
    {
        var codes = await db.Warehouses.AsNoTracking().ToDictionaryAsync(w => w.Id, w => w.Code, ct);
        if (!codes.ContainsKey(r.HomeWarehouseId)) throw new DomainException("Choose the vehicle's home site.");
        var vehicle = await db.Vehicles.FirstOrDefaultAsync(v => v.Id == id, ct) ?? throw new NotFoundException("Vehicle not found.");
        vehicle.Update(ParseEnum<VehicleType>(r.Type, "Vehicle type"), r.CapacityM3, r.CapacityKg, r.CostPerKm, r.HomeWarehouseId);
        audit.Record("masterdata.vehicle.update", "Vehicle", id.ToString(), AuditOutcome.Success, after: new { vehicle.Registration, vehicle.CapacityM3, vehicle.CostPerKm });
        await db.SaveChangesAsync(ct);
        return ToDto(vehicle, codes);
    }

    public async Task DeleteVehicleAsync(Guid id, CancellationToken ct)
    {
        var vehicle = await db.Vehicles.FirstOrDefaultAsync(v => v.Id == id, ct) ?? throw new NotFoundException("Vehicle not found.");
        var shipments = await db.Shipments.CountAsync(s => s.VehicleId == id, ct);
        if (shipments > 0) throw new ConflictException($"{vehicle.Registration} cannot be deleted: it has {Describe((shipments, "shipment"))} on record.");
        db.Vehicles.Remove(vehicle);
        audit.Record("masterdata.vehicle.delete", "Vehicle", id.ToString(), AuditOutcome.Success, before: new { vehicle.Registration });
        await db.SaveChangesAsync(ct);
    }

    private static VehicleMasterDto ToDto(Vehicle v, IReadOnlyDictionary<Guid, string> codes) =>
        new(v.Id, v.Registration, v.Type.ToString(), v.CapacityM3, v.CapacityKg, v.CostPerKm, v.HomeWarehouseId, codes.GetValueOrDefault(v.HomeWarehouseId, "?"),
            v.Status.ToString());

    // ── Products ────────────────────────────────────────────────────────────────────────────────────────

    public async Task<IReadOnlyList<ProductMasterDto>> ProductsAsync(CancellationToken ct) =>
        (await db.Products.AsNoTracking().OrderBy(p => p.Sku).ToListAsync(ct)).Select(ToDto).ToList();

    public async Task<ProductMasterDto> CreateProductAsync(ProductRequest r, CancellationToken ct)
    {
        var product = new Product(tenant.RequireWorkspace(), r.Sku, r.Name, await CategoryNameAsync(r.Category, ct), r.UnitCost, r.UnitPrice, r.UnitVolumeM3,
            r.UnitWeightKg);
        var lower = product.Sku.ToLower();
        if (await db.Products.AnyAsync(p => p.Sku.ToLower() == lower, ct)) throw new ConflictException($"There is already a product with SKU {product.Sku}.");
        db.Products.Add(product);
        audit.Record("masterdata.product.create", "Product", product.Id.ToString(), AuditOutcome.Success, after: new { product.Sku, product.Name, product.Category });
        await db.SaveChangesAsync(ct);
        return ToDto(product);
    }

    public async Task<ProductMasterDto> UpdateProductAsync(Guid id, ProductRequest r, CancellationToken ct)
    {
        var product = await db.Products.FirstOrDefaultAsync(p => p.Id == id, ct) ?? throw new NotFoundException("Product not found.");
        var before = ToDto(product);
        product.Update(r.Name, await CategoryNameAsync(r.Category, ct), r.UnitCost, r.UnitPrice, r.UnitVolumeM3, r.UnitWeightKg);
        audit.Record("masterdata.product.update", "Product", id.ToString(), AuditOutcome.Success, before: before, after: ToDto(product));
        await db.SaveChangesAsync(ct);
        return ToDto(product);
    }

    public async Task DeleteProductAsync(Guid id, CancellationToken ct)
    {
        var product = await db.Products.FirstOrDefaultAsync(p => p.Id == id, ct) ?? throw new NotFoundException("Product not found.");
        var stocked = await db.InventoryBalances.CountAsync(b => b.ProductId == id && b.OnHand > 0, ct);
        var history = await db.ShipmentLines.CountAsync(l => l.ProductId == id, ct) + await db.SupplierOrders.CountAsync(o => o.ProductId == id, ct)
                      + await db.Rfqs.CountAsync(r => r.ProductId == id, ct) + await db.StockMovements.CountAsync(m => m.ProductId == id, ct);
        if (stocked + history > 0)
            throw new ConflictException($"{product.Sku} cannot be deleted: it has {Describe((stocked, "site holding stock"), (history, "historical record"))}.");
        db.InventoryBalances.RemoveRange(await db.InventoryBalances.Where(b => b.ProductId == id).ToListAsync(ct));
        db.Products.Remove(product);
        audit.Record("masterdata.product.delete", "Product", id.ToString(), AuditOutcome.Success, before: new { product.Sku, product.Name });
        await db.SaveChangesAsync(ct);
    }

    private static ProductMasterDto ToDto(Product p) =>
        new(p.Id, p.Sku, p.Name, p.Category, p.UnitCost, p.UnitPrice, p.UnitVolumeM3, p.UnitWeightKg);

    // ── Suppliers ───────────────────────────────────────────────────────────────────────────────────────

    public async Task<IReadOnlyList<SupplierMasterDto>> SuppliersAsync(CancellationToken ct) =>
        (await db.Suppliers.AsNoTracking().OrderBy(s => s.Code).ToListAsync(ct)).Select(ToDto).ToList();

    public async Task<SupplierMasterDto> CreateSupplierAsync(SupplierRequest r, CancellationToken ct)
    {
        var supplier = new Supplier(tenant.RequireWorkspace(), r.Code, r.Name, r.City, r.Latitude, r.Longitude, await CategoryNamesAsync(r.Categories, ct),
            r.LeadTimeDays);
        if (await db.Suppliers.AnyAsync(s => s.Code == supplier.Code, ct)) throw new ConflictException($"There is already a supplier with code {supplier.Code}.");
        db.Suppliers.Add(supplier);
        audit.Record("masterdata.supplier.create", "Supplier", supplier.Id.ToString(), AuditOutcome.Success, after: new { supplier.Code, supplier.Name });
        await db.SaveChangesAsync(ct);
        return ToDto(supplier);
    }

    public async Task<SupplierMasterDto> UpdateSupplierAsync(Guid id, SupplierRequest r, CancellationToken ct)
    {
        var supplier = await db.Suppliers.FirstOrDefaultAsync(s => s.Id == id, ct) ?? throw new NotFoundException("Supplier not found.");
        supplier.Update(r.Name, r.City, r.Latitude, r.Longitude, await CategoryNamesAsync(r.Categories, ct), r.LeadTimeDays);
        audit.Record("masterdata.supplier.update", "Supplier", id.ToString(), AuditOutcome.Success, after: ToDto(supplier));
        await db.SaveChangesAsync(ct);
        return ToDto(supplier);
    }

    public async Task DeleteSupplierAsync(Guid id, CancellationToken ct)
    {
        var supplier = await db.Suppliers.FirstOrDefaultAsync(s => s.Id == id, ct) ?? throw new NotFoundException("Supplier not found.");
        var orders = await db.SupplierOrders.CountAsync(o => o.SupplierId == id, ct) + await db.RfqQuotes.CountAsync(q => q.SupplierId == id, ct);
        if (orders > 0) throw new ConflictException($"{supplier.Code} cannot be deleted: it has {Describe((orders, "procurement record"))} on record.");
        db.Suppliers.Remove(supplier);
        audit.Record("masterdata.supplier.delete", "Supplier", id.ToString(), AuditOutcome.Success, before: new { supplier.Code, supplier.Name });
        await db.SaveChangesAsync(ct);
    }

    private async Task<List<string>> CategoryNamesAsync(IReadOnlyList<string>? names, CancellationToken ct)
    {
        if (names is not { Count: > 0 }) throw new DomainException("Choose at least one category the supplier supplies.");
        var result = new List<string>();
        foreach (var n in names) result.Add(await CategoryNameAsync(n, ct));
        return result;
    }

    private static SupplierMasterDto ToDto(Supplier s) => new(s.Id, s.Code, s.Name, s.City, s.Latitude, s.Longitude, s.Categories, s.LeadTimeDays);

    // ── Stock policies ──────────────────────────────────────────────────────────────────────────────────

    public async Task<IReadOnlyList<StockPolicyDto>> StockPoliciesAsync(Guid? warehouseId, CancellationToken ct)
    {
        var codes = await db.Warehouses.AsNoTracking().ToDictionaryAsync(w => w.Id, w => w.Code, ct);
        var q = db.InventoryBalances.AsNoTracking().Include(b => b.Product).AsQueryable();
        if (warehouseId is { } w) q = q.Where(b => b.WarehouseId == w);
        return (await q.ToListAsync(ct)).Select(b => ToDto(b, codes))
            .OrderBy(p => p.WarehouseCode).ThenBy(p => p.Sku).ToList();
    }

    /// <summary>Sets the safety stock and reorder point of a product at a site, starting to track it there if needed.</summary>
    public async Task<StockPolicyDto> SetStockPolicyAsync(StockPolicyRequest r, CancellationToken ct)
    {
        var codes = await db.Warehouses.AsNoTracking().ToDictionaryAsync(w => w.Id, w => w.Code, ct);
        if (!codes.ContainsKey(r.WarehouseId)) throw new DomainException("Choose a site of this workspace.");
        var product = await db.Products.FirstOrDefaultAsync(p => p.Id == r.ProductId, ct) ?? throw new DomainException("Choose a product of this workspace.");
        var balance = await db.InventoryBalances.Include(b => b.Product).FirstOrDefaultAsync(b => b.WarehouseId == r.WarehouseId && b.ProductId == r.ProductId, ct);
        if (balance is null)
        {
            balance = InventoryBalance.Empty(tenant.RequireWorkspace(), r.WarehouseId, r.ProductId);
            db.InventoryBalances.Add(balance);
        }
        var before = new { balance.SafetyStock, balance.ReorderPoint };
        balance.SetPolicy(r.SafetyStock, r.ReorderPoint);
        audit.Record("masterdata.policy.set", "InventoryBalance", balance.Id.ToString(), AuditOutcome.Success, before: before,
            after: new { site = codes[r.WarehouseId], product.Sku, balance.SafetyStock, balance.ReorderPoint });
        await db.SaveChangesAsync(ct);
        return ToDto(balance, codes, product);
    }

    private static StockPolicyDto ToDto(InventoryBalance b, IReadOnlyDictionary<Guid, string> codes, Product? product = null)
    {
        var p = product ?? b.Product;
        return new StockPolicyDto(b.Id, b.WarehouseId, codes.GetValueOrDefault(b.WarehouseId, "?"), b.ProductId, p?.Sku ?? "?", p?.Name ?? "?", b.OnHand,
            b.SafetyStock, b.ReorderPoint, b.AverageDailyDemand);
    }

    // ── Helpers ─────────────────────────────────────────────────────────────────────────────────────────

    internal static T ParseEnum<T>(string? value, string field) where T : struct, Enum
    {
        var v = (value ?? "").Trim().Replace(" ", "");
        if (Enum.TryParse<T>(v, true, out var parsed) && Enum.IsDefined(parsed)) return parsed;
        throw new DomainException($"{field} must be one of {string.Join(", ", Enum.GetNames<T>())}.");
    }

    private static string Describe(params (int Count, string Noun)[] parts) =>
        string.Join(", ", parts.Where(p => p.Count > 0).Select(p => $"{p.Count:N0} {p.Noun}{(p.Count == 1 ? "" : "s")}"));
}
