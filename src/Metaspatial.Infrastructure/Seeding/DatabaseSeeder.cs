using Metaspatial.Application.Simulation;
using Metaspatial.Domain.Access;
using Metaspatial.Domain.Inventory;
using Metaspatial.Domain.Logistics;
using Metaspatial.Domain.Network;
using Metaspatial.Domain.Procurement;
using Metaspatial.Domain.Tenancy;
using Metaspatial.Infrastructure.Identity;
using Metaspatial.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Metaspatial.Infrastructure.Seeding;

/// <summary>
/// Synchronises the permission catalog and seeds the simulated demo tenants. Idempotent: existing tenants are left untouched.
/// All operational data produced here is simulated and labelled as such in the UI.
/// </summary>
public sealed class DatabaseSeeder(AppDbContext db, UserManager<AppUser> users, IConfiguration config, ILogger<DatabaseSeeder> log)
{
    public const int Seed = 2026;

    /// <summary>Scales catalog demand to a regional distributor's volume.</summary>
    private const decimal DemandScale = 4m;
    public static readonly DateTimeOffset SimulationStart = new(2026, 10, 1, 0, 30, 0, TimeSpan.Zero); // 06:00 IST, start of Q4

    public static readonly DemoCatalog.UserSeed[] SouthernUsers =
    [
        new("viewer@southern.example", "Kavya Iyer", SystemRoles.Viewer),
        new("planner@southern.example", "Arjun Menon", SystemRoles.Planner),
        new("procurement@southern.example", "Priya Raghavan", SystemRoles.Procurement),
        new("logistics@southern.example", "Vikram Rao", SystemRoles.Logistics),
        new("finance@southern.example", "Meera Krishnan", SystemRoles.Finance),
        new("director@southern.example", "Rahul Subramanian", SystemRoles.Director),
        new("admin@southern.example", "Ananya Reddy", SystemRoles.Admin),
    ];

    public static readonly DemoCatalog.UserSeed[] NorthwindUsers =
    [
        new("admin@northwind.example", "Sanjay Gupta", SystemRoles.Admin),
        new("director@northwind.example", "Neha Kapoor", SystemRoles.Director),
    ];

    public async Task SeedAsync(CancellationToken ct = default)
    {
        await SyncPermissionsAsync(ct);

        // The demo companies are fictional and simulated. They are created only when explicitly requested (local demos and
        // automated tests), never by default, so a production database starts empty and is set up through first-run setup.
        if (!config.GetValue("Seed:Demo", false)) return;
        var password = config["Seed:DemoPassword"];
        if (string.IsNullOrWhiteSpace(password))
        {
            log.LogWarning("Seed:Demo is on but Seed:DemoPassword is not configured; demo tenants were not seeded. See README → Configuration.");
            return;
        }

        if (!await db.Organizations.AnyAsync(o => o.Slug == "southern-electronics", ct))
            await InTransactionAsync(() => SeedSouthernAsync(password, ct), ct);
        if (!await db.Organizations.AnyAsync(o => o.Slug == "northwind", ct))
            await InTransactionAsync(() => SeedNorthwindAsync(password, ct), ct);
        await InTransactionAsync(() => EnsureSuppliersAsync(ct), ct);
    }

    /// <summary>Runs seeding as one retriable, transactional unit (compatible with the retrying execution strategy).</summary>
    private Task InTransactionAsync(Func<Task> work, CancellationToken ct) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await work();
            await tx.CommitAsync(ct);
        });

    private async Task SyncPermissionsAsync(CancellationToken ct)
    {
        var existing = await db.PermissionRecords.Select(p => p.Key).ToListAsync(ct);
        var added = Permissions.All.Where(p => !existing.Contains(p.Key)).ToList();
        foreach (var p in added)
            db.PermissionRecords.Add(new PermissionRecord(p.Key, p.Module, p.Description));
        await db.SaveChangesAsync(ct);

        // A permission that is new to this database is granted once to the system roles whose template includes it, so existing
        // organizations get new modules without manual role edits. This runs only when the key first appears; if an
        // administrator later removes it from a role, it stays removed.
        if (added.Count == 0 || existing.Count == 0) return;
        var keys = added.Select(p => p.Key).ToHashSet();
        var roles = await db.Set<Role>().Include(r => r.Permissions).Where(r => r.IsSystem).ToListAsync(ct);
        foreach (var role in roles)
        {
            var template = SystemRoles.Templates.FirstOrDefault(t => t.Key == role.Key);
            if (template is null) continue;
            var grant = template.Permissions.Where(keys.Contains).ToList();
            if (grant.Count > 0) role.SetPermissions(role.Permissions.Select(p => p.PermissionKey).Concat(grant));
        }
        await db.SaveChangesAsync(ct);
    }

    private async Task<Dictionary<string, Role>> CreateRolesAsync(Organization org, CancellationToken ct)
    {
        var roles = new Dictionary<string, Role>();
        foreach (var t in SystemRoles.Templates)
        {
            var role = new Role(org.Id, t.Key, t.Name, t.Description, t.ApprovalLimit, isSystem: true);
            role.SetPermissions(t.Permissions);
            db.Set<Role>().Add(role);
            roles[t.Key] = role;
        }
        await db.SaveChangesAsync(ct);
        return roles;
    }

    private async Task AddMembersAsync(Workspace ws, Dictionary<string, Role> roles, IEnumerable<DemoCatalog.UserSeed> seeds, string password,
        CancellationToken ct)
    {
        foreach (var s in seeds)
        {
            var user = await users.FindByEmailAsync(s.Email);
            if (user is null)
            {
                user = new AppUser { UserName = s.Email, Email = s.Email, EmailConfirmed = true, DisplayName = s.DisplayName };
                var result = await users.CreateAsync(user, password);
                if (!result.Succeeded)
                    throw new InvalidOperationException($"Could not create demo user {s.Email}: {string.Join("; ", result.Errors.Select(e => e.Description))}");
            }
            db.WorkspaceMembers.Add(new WorkspaceMember(ws.Id, user.Id, roles[s.RoleKey].Id));
        }
        await db.SaveChangesAsync(ct);
    }

    private async Task SeedSouthernAsync(string password, CancellationToken ct)
    {
        var rng = new Random(Seed);

        var org = new Organization("Southern Electronics Distribution", "southern-electronics");
        db.Organizations.Add(org);
        var ws = new Workspace(org.Id, "South India Network · FY26 Q4", "south-india", SimulationStart, mode: WorkspaceMode.Simulated);
        db.Workspaces.Add(ws);
        await db.SaveChangesAsync(ct);

        var roles = await CreateRolesAsync(org, ct);
        await AddMembersAsync(ws, roles, SouthernUsers, password, ct);

        db.Categories.AddRange(DemoCategories.All.Select(c => new Category(ws.Id, c)));
        // Products
        var products = DemoCatalog.Products
            .Select(p => new Product(ws.Id, p.Sku, p.Name, p.Category, p.Cost, p.Price, p.VolumeM3, p.WeightKg))
            .ToList();
        db.Products.AddRange(products);

        // Stock plan first, so warehouse capacity reflects a realistic utilization target.
        var plan = new List<(DemoCatalog.WarehouseSeed W, DemoCatalog.ProductSeed P, Product Product, int OnHand, int Safety, int Reorder, decimal Demand)>();
        foreach (var w in DemoCatalog.Warehouses)
        {
            foreach (var (p, product) in DemoCatalog.Products.Zip(products))
            {
                var demand = Math.Round(p.NetworkDailyDemand * DemandScale * w.DemandShare, 2);
                // Hub replenishes from suppliers (≈10 day lead time); regional DCs from the hub (≈2 days).
                var (ssDays, leadDays) = w.IsHub ? (7m, 10m) : (4m, 2m);
                var safety = (int)Math.Ceiling(demand * ssDays);
                var reorder = safety + (int)Math.Ceiling(demand * leadDays);
                var cover = CoverDays(rng, w, p);
                var onHand = (int)Math.Round(demand * cover);
                plan.Add((w, p, product, onHand, safety, reorder, demand));
            }
        }

        var warehouses = new Dictionary<string, Warehouse>();
        foreach (var w in DemoCatalog.Warehouses)
        {
            var items = plan.Where(x => x.W == w).ToList();
            var used = items.Sum(x => x.OnHand * x.P.VolumeM3);
            var capacity = Math.Ceiling(used / w.TargetUtilization / 10) * 10;
            var wh = new Warehouse(ws.Id, w.Code, w.Name, w.City, w.IsHub ? WarehouseKind.Hub : WarehouseKind.Regional, w.Lat, w.Lon,
                capacity, w.Docks);

            // Storage zones slotted by category, sized from the category's share of stock plus headroom.
            var storageCapacity = capacity * 0.82m;
            var index = 0;
            foreach (var group in items.GroupBy(x => x.P.Category).OrderByDescending(g => g.Sum(x => x.OnHand * x.P.VolumeM3)))
            {
                var share = used == 0 ? 0 : group.Sum(x => x.OnHand * x.P.VolumeM3) / used;
                var zoneCap = Math.Max(20, Math.Round(storageCapacity * share, 0));
                wh.AddZone($"S{++index:00}", $"{group.Key} storage", ZoneKind.Storage, zoneCap, group.Key);
            }
            wh.AddZone("IN", "Inbound receiving", ZoneKind.Inbound, Math.Round(capacity * 0.07m, 0));
            wh.AddZone("STG", "Cross-dock staging", ZoneKind.Staging, Math.Round(capacity * 0.05m, 0));
            wh.AddZone("OUT", "Outbound dispatch", ZoneKind.Outbound, Math.Round(capacity * 0.06m, 0));
            db.Warehouses.Add(wh);
            warehouses[w.Code] = wh;
        }
        await db.SaveChangesAsync(ct);

        foreach (var x in plan)
            db.InventoryBalances.Add(new InventoryBalance(ws.Id, warehouses[x.W.Code].Id, x.Product.Id, x.OnHand, x.Safety, x.Reorder, x.Demand));

        var lanes = new Dictionary<(string, string), TransportLane>();
        foreach (var l in DemoCatalog.Lanes)
        {
            var lane = new TransportLane(ws.Id, warehouses[l.From].Id, warehouses[l.To].Id, l.Corridor, l.Km, l.Hours, l.Toll);
            db.TransportLanes.Add(lane);
            lanes[(l.From, l.To)] = lane;
        }

        var vehicles = new Dictionary<string, Vehicle>();
        foreach (var v in DemoCatalog.Vehicles)
        {
            var (m3, kg, cpk) = DemoCatalog.Spec(v.Type);
            var vehicle = new Vehicle(ws.Id, v.Registration, v.Type, m3, kg, cpk, warehouses[v.Home].Id);
            db.Vehicles.Add(vehicle);
            vehicles[v.Registration] = vehicle;
        }
        await db.SaveChangesAsync(ct);

        // Shipments already moving when the simulation clock starts.
        var bySku = products.ToDictionary(p => p.Sku);
        void Ship(string number, string from, string to, string reg, double departedHoursAgo, (string Sku, int Qty)[] lines,
            double? delayHours = null, bool departed = true)
        {
            var lane = lanes.TryGetValue((from, to), out var l) ? l : lanes[(to, from)];
            var departure = SimulationStart.AddHours(-departedHoursAgo);
            var eta = departure.AddHours((double)lane.TransitHours);
            var s = new Shipment(ws.Id, number, warehouses[from].Id, warehouses[to].Id, lane.Id, vehicles[reg].Id, departure, eta);
            foreach (var (sku, qty) in lines) s.AddLine(bySku[sku].Id, qty);
            if (departed)
            {
                s.MarkDeparted(departure);
                vehicles[reg].Depart();
                if (delayHours is { } d) s.MarkDelayed(eta.AddHours(d));
            }
            db.Shipments.Add(s);
        }

        Ship("SHP-26-1001", "CHN-HUB", "BLR-DC", "TN-09-AX-4521", 5.0,
            [("SPH-VNO-128", 420), ("SPH-KA15-064", 600), ("TV-LV-43FHD", 90), ("AUD-KP-LITE", 900), ("ACC-USBC-2M", 2400)]);
        Ship("SHP-26-1002", "CHN-HUB", "HYD-DC", "TN-09-AX-4522", 8.5,
            [("LAP-OA14-I5", 60), ("LAP-LB15-R5", 80), ("TV-LV-55UHD", 70), ("NET-ORX-3000", 220), ("WRB-FB-04", 500)]);
        Ship("SHP-26-1003", "CHN-HUB", "CBE-DC", "TN-09-BK-1180", 3.5,
            [("TV-LV-32HD", 40), ("SPH-KA15-128", 150), ("APL-IC-SM", 60)], delayHours: 2.5);
        Ship("SHP-26-1004", "BLR-DC", "HYD-DC", "KA-53-MD-2207", 2.0,
            [("AUD-KP-ANC", 300), ("WRB-SW-PRO", 120), ("ACC-PB-20K", 400)]);
        Ship("SHP-26-1005", "CHN-HUB", "BLR-DC", "TN-09-AX-4523", -3.0,
            [("LAP-OA14-I7", 30), ("APL-RV-S7", 25), ("NET-OM6-3P", 40)], departed: false);

        await db.SaveChangesAsync(ct);
        await new SimulationBaselines(db).CaptureAsync(ws, ct);
        log.LogInformation("Seeded simulated tenant {Org} with {Products} products and {Warehouses} warehouses",
            org.Slug, products.Count, warehouses.Count);
    }

    /// <summary>
    /// Days of cover per stocking position. Mostly healthy, with deliberate festival-season pressure:
    /// Coimbatore is short on TVs and phones, Hyderabad on laptops, Bengaluru is running low on audio.
    /// </summary>
    private static decimal CoverDays(Random rng, DemoCatalog.WarehouseSeed w, DemoCatalog.ProductSeed p)
    {
        decimal Between(double a, double b) => (decimal)(a + rng.NextDouble() * (b - a));
        if (w.IsHub) return Between(18, 38);
        return (w.Code, p.Category) switch
        {
            ("CBE-DC", DemoCategories.Televisions) => Between(0, 3),
            ("CBE-DC", DemoCategories.Smartphones) => Between(0.5, 3.5),
            ("HYD-DC", DemoCategories.Laptops) => Between(2, 4.5),
            ("BLR-DC", DemoCategories.Audio) => Between(5, 7.5),
            _ => Between(8, 24),
        };
    }

    /// <summary>
    /// Adds the supplier base and its delivery history to the South India workspace if it has none yet (also for databases seeded
    /// before suppliers existed). History is 90 days of hub purchase orders received before the simulation starts; whether each one
    /// was on time follows the supplier's hidden reliability, so the scorecards have real evidence from the first minute.
    /// </summary>
    private async Task EnsureSuppliersAsync(CancellationToken ct)
    {
        var ws = await db.Workspaces.IgnoreQueryFilters().FirstOrDefaultAsync(w => w.Slug == "south-india", ct);
        if (ws is null || await db.Suppliers.IgnoreQueryFilters().AnyAsync(s => s.WorkspaceId == ws.Id, ct)) return;

        var hub = await db.Warehouses.IgnoreQueryFilters().FirstAsync(w => w.WorkspaceId == ws.Id && w.Kind == WarehouseKind.Hub, ct);
        var products = await db.Products.IgnoreQueryFilters().Where(p => p.WorkspaceId == ws.Id).OrderBy(p => p.Sku).ToListAsync(ct);
        var demand = await db.InventoryBalances.IgnoreQueryFilters().Where(b => b.WorkspaceId == ws.Id)
            .GroupBy(b => b.ProductId).Select(g => new { g.Key, Daily = g.Sum(b => b.AverageDailyDemand) }).ToDictionaryAsync(x => x.Key, x => x.Daily, ct);
        var rng = new Random(Seed + 6);
        var serial = 0;

        foreach (var s in DemoCatalog.Suppliers)
        {
            var supplier = new Supplier(ws.Id, s.Code, s.Name, s.City, s.Lat, s.Lon, s.Categories, s.LeadDays, s.PriceIndex, s.Reliability);
            db.Suppliers.Add(supplier);
            var km = SourcingModel.DistanceKm(s.Lat, s.Lon, hub.Latitude, hub.Longitude);
            var transit = SourcingModel.TransitHours(km);
            var range = products.Where(p => supplier.Supplies(p.Category)).ToList();
            for (var i = 0; i < 12; i++)
            {
                var p = range[rng.Next(range.Count)];
                var units = Math.Max(20, (int)Math.Round(demand.GetValueOrDefault(p.Id, 10) * (decimal)(5 + rng.NextDouble() * 10)));
                var ordered = SimulationStart.AddDays(-90 + i * 7 + rng.NextDouble() * 4);
                var lead = SourcingModel.LeadTimeHours(s.LeadDays, transit, rng.NextDouble());
                var promised = ordered.AddHours(lead);
                var received = promised + SourcingModel.Slip(s.Reliability, rng.NextDouble(), rng.NextDouble());
                if (received >= SimulationStart) continue; // history only
                var price = SourcingModel.UnitPrice(p.UnitCost, s.PriceIndex, rng.NextDouble(), units);
                var freight = SourcingModel.Freight(units * p.UnitVolumeM3, km);
                db.SupplierOrders.Add(SupplierOrder.History(ws.Id, $"PO-26-H{++serial:000}", hub.Id, p.Id, units, supplier.Id, price, freight,
                    ordered, promised, received));
            }
        }
        await db.SaveChangesAsync(ct);
        log.LogInformation("Added {Suppliers} simulated suppliers and {Orders} historical purchase orders to {Workspace}",
            DemoCatalog.Suppliers.Length, serial, ws.Slug);
    }

    private async Task SeedNorthwindAsync(string password, CancellationToken ct)
    {
        var org = new Organization("Northwind Components", "northwind");
        db.Organizations.Add(org);
        var ws = new Workspace(org.Id, "North Region", "north", SimulationStart, mode: WorkspaceMode.Simulated);
        db.Workspaces.Add(ws);
        await db.SaveChangesAsync(ct);

        var roles = await CreateRolesAsync(org, ct);
        await AddMembersAsync(ws, roles, NorthwindUsers, password, ct);

        var wh = new Warehouse(ws.Id, "DEL-DC", "Delhi NCR Fulfilment Centre", "Delhi", WarehouseKind.Hub, 28.4595, 77.0266, 9000, 8);
        wh.AddZone("S01", "General storage", ZoneKind.Storage, 7000, DemoCategories.Accessories);
        db.Warehouses.Add(wh);
        var product = new Product(ws.Id, "NW-CBL-01", "Northwind Industrial Cable", DemoCategories.Accessories, 300, 520, 0.001m, 0.2m);
        db.Products.Add(product);
        db.Categories.Add(new Category(ws.Id, DemoCategories.Accessories));
        await db.SaveChangesAsync(ct);
        db.InventoryBalances.Add(new InventoryBalance(ws.Id, wh.Id, product.Id, 5000, 400, 900, 120));
        await db.SaveChangesAsync(ct);
        await new SimulationBaselines(db).CaptureAsync(ws, ct);
    }
}
