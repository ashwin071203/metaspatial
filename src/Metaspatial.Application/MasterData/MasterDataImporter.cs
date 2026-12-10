using Metaspatial.Application.Abstractions;
using Metaspatial.Application.Access;
using Metaspatial.Contracts.MasterData;
using Metaspatial.Domain.Audit;
using Metaspatial.Domain.Common;
using Metaspatial.Domain.Inventory;
using Metaspatial.Domain.Logistics;
using Metaspatial.Domain.Network;
using Metaspatial.Domain.Procurement;
using Microsoft.EntityFrameworkCore;
using static Metaspatial.Application.MasterData.ImportRunner;

namespace Metaspatial.Application.MasterData;

/// <summary>
/// CSV import of master data. Each kind matches existing records on its identifier and updates them; new identifiers create
/// records. Import categories first, then sites, zones, lanes, vehicles, products, suppliers and stock policies.
/// </summary>
public sealed class MasterDataImporter(IAppDbContext db, ITenantContext tenant, IAuditLog audit)
{
    public static readonly IReadOnlyList<ImportDefinition> Definitions =
    [
        new("categories", "Categories", "Product categories, e.g. Televisions or Frozen foods.", "name",
        [
            Col("name", true, "Category name (up to 32 characters).", "Televisions"),
            Col("description", false, "Optional note.", "LED and OLED TVs"),
        ]),
        new("sites", "Sites", "Warehouses and distribution centres.", "code",
        [
            Col("code", true, "Short site code, e.g. CBE-DC (letters, digits, - _ . /).", "CBE-DC"),
            Col("name", true, "Site name.", "Coimbatore Distribution Centre"),
            Col("city", true, "City.", "Coimbatore"),
            Col("kind", false, "Hub or Regional (default Regional).", "Regional"),
            Col("latitude", true, "Latitude in decimal degrees (places the site on the twin).", "11.0168"),
            Col("longitude", true, "Longitude in decimal degrees.", "76.9558"),
            Col("capacity_m3", true, "Usable storage volume in cubic metres.", "1200"),
            Col("docks", false, "Number of loading docks (default 1).", "4"),
        ]),
        new("zones", "Storage zones", "Zones inside a site, optionally dedicated to a category.", "site_code + zone_code",
        [
            Col("site_code", true, "Code of an existing site.", "CBE-DC"),
            Col("zone_code", true, "Zone code, unique within the site.", "S01"),
            Col("name", true, "Zone name.", "TV storage"),
            Col("kind", false, "Storage, Inbound, Outbound or Staging (default Storage).", "Storage"),
            Col("capacity_m3", true, "Zone volume in cubic metres.", "400"),
            Col("category", false, "Category stored here (must exist).", "Televisions"),
        ]),
        new("lanes", "Lanes", "Road lanes between two sites; a lane runs both ways.", "origin_code + destination_code (either direction)",
        [
            Col("origin_code", true, "Code of one site.", "BLR-HUB"),
            Col("destination_code", true, "Code of the other site.", "CBE-DC"),
            Col("route_name", false, "Name of the route (default: the two codes).", "NH-544 via Salem"),
            Col("distance_km", true, "Road distance in km.", "365"),
            Col("transit_hours", true, "Typical driving time in hours.", "7.5"),
            Col("toll_per_trip", false, "Tolls per one-way trip (default 0).", "1450"),
        ]),
        new("vehicles", "Fleet", "Trucks and vans, each based at a home site.", "registration",
        [
            Col("registration", true, "Registration number.", "TN 38 AB 1234"),
            Col("type", false, "Lcv14Ft, Truck20Ft, Truck32Ft or Other (default Other).", "Truck20Ft"),
            Col("capacity_m3", true, "Load volume in cubic metres.", "32"),
            Col("payload_kg", true, "Maximum payload in kg.", "7000"),
            Col("cost_per_km", true, "Running cost per km.", "38"),
            Col("home_site_code", true, "Code of the site the vehicle is based at.", "CBE-DC"),
        ]),
        new("products", "Products", "The items you stock (SKUs).", "sku",
        [
            Col("sku", true, "Stock-keeping unit (letters, digits, - _ . /).", "TV-55-OLED"),
            Col("name", true, "Product name.", "55\" OLED Television"),
            Col("category", true, "Category (must exist).", "Televisions"),
            Col("unit_cost", true, "Standard cost per unit.", "62000"),
            Col("unit_price", true, "Selling price per unit.", "84990"),
            Col("unit_volume_m3", true, "Packed volume per unit in cubic metres.", "0.21"),
            Col("unit_weight_kg", false, "Packed weight per unit in kg (default 0).", "24"),
        ]),
        new("suppliers", "Suppliers", "Who you buy from, and which categories they supply.", "code",
        [
            Col("code", true, "Short supplier code.", "KNK"),
            Col("name", true, "Supplier name.", "Konkan Trade Imports"),
            Col("city", true, "City the goods ship from.", "Bhiwandi"),
            Col("categories", true, "Categories supplied, separated by ; (each must exist).", "Televisions;Audio"),
            Col("lead_time_days", true, "Usual days from order to dispatch (1–60).", "8"),
            Col("latitude", false, "Optional latitude.", "19.2813"),
            Col("longitude", false, "Optional longitude.", "73.0483"),
        ]),
        new("stock-policies", "Stock policies", "Safety stock and reorder point of a product at a site.", "site_code + sku",
        [
            Col("site_code", true, "Code of an existing site.", "CBE-DC"),
            Col("sku", true, "SKU of an existing product.", "TV-55-OLED"),
            Col("safety_stock", true, "Units kept as a buffer; below this the position is critical.", "20"),
            Col("reorder_point", true, "Reorder when available stock falls to this (≥ safety stock).", "45"),
        ]),
    ];

    public static ImportDefinition? Find(string kind) => Definitions.FirstOrDefault(d => d.Kind == kind);

    public async Task<ImportResultDto> ImportAsync(string kind, string? text, bool dryRun, CancellationToken ct)
    {
        var def = Find(kind) ?? throw new NotFoundException($"Unknown import “{kind}”.");
        var ws = tenant.RequireWorkspace();
        var s = await LoadAsync(kind, ct);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Once(string key, string what)
        {
            if (!seen.Add(key)) throw new DomainException($"{what} appears more than once in the file.");
        }

        Task<bool> Apply(ImportRow r)
        {
            switch (kind)
            {
                case "categories":
                {
                    var name = Guard.Text(r.Req("name"), "name", Category.MaxNameLength);
                    Once(name, $"Category {name}");
                    if (s.Categories.TryGetValue(name, out var existing))
                    {
                        existing.Update(existing.Name, r.Opt("description") ?? existing.Description);
                        return Task.FromResult(false);
                    }
                    var c = new Category(ws, name, r.Opt("description"));
                    s.Categories[name] = c;
                    s.Add(() => db.Categories.Add(c));
                    return Task.FromResult(true);
                }
                case "sites":
                {
                    var code = Guard.Code(r.Req("code"), "code", Warehouse.MaxCodeLength);
                    Once(code, $"Site {code}");
                    var kindValue = MasterDataService.ParseEnum<WarehouseKind>(r.Opt("kind") ?? "Regional", "kind");
                    var docks = r.OptInt("docks") ?? 1;
                    if (s.Sites.TryGetValue(code, out var site))
                    {
                        site.Update(r.Req("name"), r.Req("city"), kindValue, r.Double("latitude"), r.Double("longitude"), r.Dec("capacity_m3"), docks);
                        return Task.FromResult(false);
                    }
                    site = new Warehouse(ws, code, r.Req("name"), r.Req("city"), kindValue, r.Double("latitude"), r.Double("longitude"), r.Dec("capacity_m3"), docks);
                    s.Sites[code] = site;
                    var added = site;
                    s.Add(() => db.Warehouses.Add(added));
                    return Task.FromResult(true);
                }
                case "zones":
                {
                    var site = Site(s, r.Req("site_code"));
                    var code = Guard.Code(r.Req("zone_code"), "zone_code", 16);
                    Once($"{site.Code}/{code}", $"Zone {site.Code} {code}");
                    var category = r.Opt("category") is { } cat ? CategoryName(s, cat) : null;
                    var zoneKind = MasterDataService.ParseEnum<ZoneKind>(r.Opt("kind") ?? "Storage", "kind");
                    if (site.Zones.FirstOrDefault(z => z.Code == code) is { } zone)
                    {
                        zone.Update(r.Req("name"), zoneKind, r.Dec("capacity_m3"), category);
                        return Task.FromResult(false);
                    }
                    var created = site.AddZone(code, r.Req("name"), zoneKind, r.Dec("capacity_m3"), category);
                    s.Add(() => db.WarehouseZones.Add(created));
                    return Task.FromResult(true);
                }
                case "lanes":
                {
                    var a = Site(s, r.Req("origin_code"));
                    var b = Site(s, r.Req("destination_code"));
                    if (a.Id == b.Id) throw new DomainException("origin_code and destination_code must be different sites.");
                    Once(string.Join("|", new[] { a.Code, b.Code }.Order()), $"The lane {a.Code} ⇄ {b.Code}");
                    var route = r.Opt("route_name") ?? $"{a.Code} – {b.Code}";
                    var lane = s.Lanes.FirstOrDefault(l => l.Connects(a.Id, b.Id));
                    if (lane is not null)
                    {
                        lane.Update(route, r.Dec("distance_km"), r.Dec("transit_hours"), r.OptDec("toll_per_trip") ?? 0);
                        return Task.FromResult(false);
                    }
                    lane = new TransportLane(ws, a.Id, b.Id, route, r.Dec("distance_km"), r.Dec("transit_hours"), r.OptDec("toll_per_trip") ?? 0);
                    s.Lanes.Add(lane);
                    var added = lane;
                    s.Add(() => db.TransportLanes.Add(added));
                    return Task.FromResult(true);
                }
                case "vehicles":
                {
                    var registration = Guard.Text(r.Req("registration"), "registration", 20).ToUpperInvariant();
                    Once(registration, $"Vehicle {registration}");
                    var home = Site(s, r.Req("home_site_code"));
                    var type = MasterDataService.ParseEnum<VehicleType>(r.Opt("type") ?? "Other", "type");
                    if (s.Vehicles.TryGetValue(registration, out var vehicle))
                    {
                        vehicle.Update(type, r.Dec("capacity_m3"), r.Dec("payload_kg"), r.Dec("cost_per_km"), home.Id);
                        return Task.FromResult(false);
                    }
                    vehicle = new Vehicle(ws, registration, type, r.Dec("capacity_m3"), r.Dec("payload_kg"), r.Dec("cost_per_km"), home.Id);
                    s.Vehicles[registration] = vehicle;
                    var added = vehicle;
                    s.Add(() => db.Vehicles.Add(added));
                    return Task.FromResult(true);
                }
                case "products":
                {
                    var sku = Guard.Code(r.Req("sku"), "sku", Product.MaxSkuLength, upper: false);
                    Once(sku, $"SKU {sku}");
                    var category = CategoryName(s, r.Req("category"));
                    if (s.Products.TryGetValue(sku, out var product))
                    {
                        product.Update(r.Req("name"), category, r.Dec("unit_cost"), r.Dec("unit_price"), r.Dec("unit_volume_m3"), r.OptDec("unit_weight_kg") ?? 0);
                        return Task.FromResult(false);
                    }
                    product = new Product(ws, sku, r.Req("name"), category, r.Dec("unit_cost"), r.Dec("unit_price"), r.Dec("unit_volume_m3"),
                        r.OptDec("unit_weight_kg") ?? 0);
                    s.Products[sku] = product;
                    var added = product;
                    s.Add(() => db.Products.Add(added));
                    return Task.FromResult(true);
                }
                case "suppliers":
                {
                    var code = Guard.Code(r.Req("code"), "code", Supplier.MaxCodeLength);
                    Once(code, $"Supplier {code}");
                    var categories = r.List("categories").Select(c => CategoryName(s, c)).ToList();
                    if (categories.Count == 0) throw new DomainException("categories is empty.");
                    if (s.Suppliers.TryGetValue(code, out var supplier))
                    {
                        supplier.Update(r.Req("name"), r.Req("city"), r.OptDouble("latitude"), r.OptDouble("longitude"), categories, r.Int("lead_time_days"));
                        return Task.FromResult(false);
                    }
                    supplier = new Supplier(ws, code, r.Req("name"), r.Req("city"), r.OptDouble("latitude"), r.OptDouble("longitude"), categories,
                        r.Int("lead_time_days"));
                    s.Suppliers[code] = supplier;
                    var added = supplier;
                    s.Add(() => db.Suppliers.Add(added));
                    return Task.FromResult(true);
                }
                case "stock-policies":
                {
                    var site = Site(s, r.Req("site_code"));
                    var product = ProductBySku(s, r.Req("sku"));
                    Once($"{site.Code}/{product.Sku}", $"{product.Sku} at {site.Code}");
                    var key = (site.Id, product.Id);
                    var isNew = !s.Balances.TryGetValue(key, out var balance);
                    if (isNew)
                    {
                        balance = InventoryBalance.Empty(ws, site.Id, product.Id);
                        s.Balances[key] = balance;
                        var added = balance;
                        s.Add(() => db.InventoryBalances.Add(added));
                    }
                    balance!.SetPolicy(r.Int("safety_stock"), r.Int("reorder_point"));
                    return Task.FromResult(isNew);
                }
                default:
                    throw new NotFoundException($"Unknown import “{kind}”.");
            }
        }

        return await RunAsync(def, text, dryRun, Apply, async () =>
        {
            foreach (var add in s.Adds) add();
            audit.Record("masterdata.import", def.Label, null, AuditOutcome.Success, after: new { kind, rows = seen.Count });
            await db.SaveChangesAsync(ct);
        });
    }

    // ── Loaded state ────────────────────────────────────────────────────────────────────────────────────

    private sealed class State
    {
        public Dictionary<string, Category> Categories { get; init; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, Warehouse> Sites { get; init; } = new(StringComparer.OrdinalIgnoreCase);
        public List<TransportLane> Lanes { get; init; } = [];
        public Dictionary<string, Vehicle> Vehicles { get; init; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, Product> Products { get; init; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, Supplier> Suppliers { get; init; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<(Guid, Guid), InventoryBalance> Balances { get; init; } = [];
        public List<Action> Adds { get; } = [];
        public void Add(Action add) => Adds.Add(add);
    }

    private async Task<State> LoadAsync(string kind, CancellationToken ct)
    {
        var needsSites = kind is "sites" or "zones" or "lanes" or "vehicles" or "stock-policies";
        return new State
        {
            Categories = (await db.Categories.ToListAsync(ct)).ToDictionary(c => c.Name, StringComparer.OrdinalIgnoreCase),
            Sites = needsSites
                ? (await db.Warehouses.Include(w => w.Zones).ToListAsync(ct)).ToDictionary(w => w.Code, StringComparer.OrdinalIgnoreCase)
                : new(StringComparer.OrdinalIgnoreCase),
            Lanes = kind == "lanes" ? await db.TransportLanes.ToListAsync(ct) : [],
            Vehicles = kind == "vehicles" ? (await db.Vehicles.ToListAsync(ct)).ToDictionary(v => v.Registration, StringComparer.OrdinalIgnoreCase) : new(StringComparer.OrdinalIgnoreCase),
            Products = kind is "products" or "stock-policies"
                ? (await db.Products.ToListAsync(ct)).ToDictionary(p => p.Sku, StringComparer.OrdinalIgnoreCase)
                : new(StringComparer.OrdinalIgnoreCase),
            Suppliers = kind == "suppliers" ? (await db.Suppliers.ToListAsync(ct)).ToDictionary(x => x.Code, StringComparer.OrdinalIgnoreCase) : new(StringComparer.OrdinalIgnoreCase),
            Balances = kind == "stock-policies" ? (await db.InventoryBalances.ToListAsync(ct)).ToDictionary(b => (b.WarehouseId, b.ProductId)) : [],
        };
    }

    private static Warehouse Site(State s, string code) =>
        s.Sites.GetValueOrDefault(code.Trim()) ?? throw new DomainException($"There is no site with code {code}. Import or add the site first.");

    private static Product ProductBySku(State s, string sku) =>
        s.Products.GetValueOrDefault(sku.Trim()) ?? throw new DomainException($"There is no product with SKU {sku}. Import or add the product first.");

    private static string CategoryName(State s, string name) =>
        s.Categories.GetValueOrDefault(name.Trim())?.Name ?? throw new DomainException($"There is no category called {name}. Import or add the category first.");
}
