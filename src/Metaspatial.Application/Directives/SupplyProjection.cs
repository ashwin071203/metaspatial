using Metaspatial.Application.Abstractions;
using Metaspatial.Application.Simulation;
using Metaspatial.Domain.Inventory;
using Metaspatial.Domain.Logistics;
using Metaspatial.Domain.Network;
using Metaspatial.Domain.Simulation;
using Microsoft.EntityFrameworkCore;

namespace Metaspatial.Application.Directives;

/// <summary>Read-only copy of the network the agents plan against, loaded once per directive run.</summary>
public sealed class NetworkData
{
    public required Dictionary<Guid, Warehouse> Warehouses { get; init; }
    public required List<TransportLane> Lanes { get; init; }
    public required Dictionary<Guid, Product> Products { get; init; }
    public required List<InventoryBalance> Balances { get; init; }
    public required List<Shipment> OpenShipments { get; init; }
    public required List<Vehicle> Vehicles { get; init; }

    public Warehouse? Hub => Warehouses.Values.Where(w => w.Kind == WarehouseKind.Hub).OrderBy(w => w.Code).FirstOrDefault();

    public TransportLane? LaneBetween(Guid a, Guid b) =>
        Lanes.FirstOrDefault(l => (l.OriginWarehouseId == a && l.DestinationWarehouseId == b) || (l.OriginWarehouseId == b && l.DestinationWarehouseId == a));

    public InventoryBalance? Position(Guid warehouseId, Guid productId) =>
        Balances.FirstOrDefault(b => b.WarehouseId == warehouseId && b.ProductId == productId);

    /// <summary>Vehicles parked at a site and not already promised to a planned shipment.</summary>
    public List<Vehicle> FreeVehiclesAt(Guid warehouseId)
    {
        var promised = OpenShipments.Where(s => s.Status is ShipmentStatus.Planned or ShipmentStatus.Loading).Select(s => s.VehicleId).ToHashSet();
        return Vehicles.Where(v => v.Status == VehicleStatus.Available && v.CurrentWarehouseId == warehouseId && !promised.Contains(v.Id))
            .OrderByDescending(v => v.CapacityM3).ThenBy(v => v.Registration).ToList();
    }

    public static async Task<NetworkData> LoadAsync(IAppDbContext db, CancellationToken ct)
    {
        ShipmentStatus[] open = [ShipmentStatus.Planned, ShipmentStatus.Loading, ShipmentStatus.InTransit, ShipmentStatus.Delayed];
        return new NetworkData
        {
            Warehouses = await db.Warehouses.AsNoTracking().ToDictionaryAsync(w => w.Id, ct),
            Lanes = await db.TransportLanes.AsNoTracking().ToListAsync(ct),
            Products = await db.Products.AsNoTracking().ToDictionaryAsync(p => p.Id, ct),
            Balances = await db.InventoryBalances.AsNoTracking().ToListAsync(ct),
            OpenShipments = await db.Shipments.AsNoTracking().Include(s => s.Lines).Where(s => open.Contains(s.Status)).ToListAsync(ct),
            Vehicles = await db.Vehicles.AsNoTracking().ToListAsync(ct),
        };
    }
}

public sealed record PositionOutcome(Guid BalanceId, int Available, int Inbound, decimal Forecast, int? SafetyBreachDay, int? StockoutDay,
    int LostUnits, int Shortfall);

/// <summary>Changes an option makes to the network, applied on top of the standing policies.</summary>
public sealed class ProjectionChanges
{
    /// <summary>Stock added (+) or removed (−) at a position on a day: transfer arrivals, transfer departures, purchases.</summary>
    public Dictionary<(Guid BalanceId, int Day), int> Stock { get; } = [];

    /// <summary>Vehicles the option takes, and the first day each is back and usable for the nightly linehaul.</summary>
    public Dictionary<Guid, int> VehicleFreeFrom { get; } = [];

    public void Add(Guid balanceId, int day, int units) => Stock[(balanceId, day)] = Stock.GetValueOrDefault((balanceId, day)) + units;
}

/// <summary>
/// Day-by-day projection of every stock position in the network over the planning horizon, mirroring the simulation's
/// standing policies so options are compared like for like. Each day: arrivals land; the hub's supplier receipt tops it
/// up (order-up-to ROP + 14 days, as the engine does every morning); expected demand is served and unmet demand is lost;
/// then the nightly linehaul runs — one hub truck per regional lane, triggered at the reorder point, filling up to
/// ROP + 4 days of demand, never taking the hub below safety stock, arriving the next day, and keeping the truck away
/// for its round trip. A demand surge applies only to the directive's own positions.
/// </summary>
public static class SupplyProjection
{
    public static decimal DailyDemand(InventoryBalance b, DateTimeOffset simTime, int day, decimal surgePercent)
    {
        var date = simTime.ToOffset(DemandModel.Ist).AddDays(day).DayOfWeek;
        var weekend = date is DayOfWeek.Saturday or DayOfWeek.Sunday ? 1.15m : 1m;
        return b.AverageDailyDemand * weekend * (1 + surgePercent / 100m);
    }

    public static int DayIndex(DateTimeOffset simTime, DateTimeOffset at) => Math.Max(0, (int)Math.Floor((at - simTime).TotalDays));

    /// <summary>Whole days a truck is away on a hub → DC → hub round trip that leaves at the nightly linehaul.</summary>
    public static int RoundTripDays(TransportLane lane) => Math.Max(1, (int)Math.Ceiling((double)lane.TransitHours * 2 / 24));

    /// <summary>Projects the whole network; the result has an outcome for every balance.</summary>
    public static Dictionary<Guid, PositionOutcome> Run(NetworkData net, IReadOnlySet<Guid> surgeScope, DateTimeOffset simTime, int horizon,
        decimal surgePercent, ProjectionChanges? changes = null, CancellationToken ct = default)
    {
        var all = net.Balances;
        var stock = all.ToDictionary(b => b.Id, b => (decimal)b.Available);
        var arrivals = all.ToDictionary(b => b.Id, _ => new decimal[horizon + 1]);
        var inboundTotal = all.ToDictionary(b => b.Id, _ => 0);
        var byKey = all.ToDictionary(b => (b.WarehouseId, b.ProductId));

        foreach (var s in net.OpenShipments)
        foreach (var line in s.Lines)
        {
            if (!byKey.TryGetValue((s.DestinationWarehouseId, line.ProductId), out var b)) continue;
            var d = DayIndex(simTime, s.Eta);
            if (d >= horizon) continue;
            arrivals[b.Id][d] += line.Quantity;
            inboundTotal[b.Id] += line.Quantity;
        }
        if (changes is not null)
            foreach (var ((balanceId, d), q) in changes.Stock)
                if (d < horizon && arrivals.TryGetValue(balanceId, out var a)) a[d] += q;

        var hub = net.Hub;
        var hubTrucks = hub is null ? [] : HubTruckAvailability(net, hub, simTime, changes);
        var routes = hub is null ? [] : net.Lanes
            .Select(l => (Lane: l, Dest: l.OriginWarehouseId == hub.Id ? l.DestinationWarehouseId : l.DestinationWarehouseId == hub.Id ? l.OriginWarehouseId : Guid.Empty))
            .Where(r => r.Dest != Guid.Empty && net.Warehouses.TryGetValue(r.Dest, out var w) && w.Kind == WarehouseKind.Regional)
            .OrderBy(r => net.Warehouses[r.Dest].Code).ToList();
        var bySite = all.GroupBy(b => b.WarehouseId).ToDictionary(g => g.Key, g => g.ToList());

        var forecast = all.ToDictionary(b => b.Id, _ => 0m);
        var lost = all.ToDictionary(b => b.Id, _ => 0m);
        var breach = all.ToDictionary(b => b.Id, _ => (int?)null);
        var stockout = all.ToDictionary(b => b.Id, _ => (int?)null);
        var cumIn = all.ToDictionary(b => b.Id, _ => 0m);
        var cumDem = all.ToDictionary(b => b.Id, _ => 0m);
        var need = all.ToDictionary(b => b.Id, _ => 0m);

        for (var d = 0; d < horizon; d++)
        {
            ct.ThrowIfCancellationRequested();
            foreach (var b in all)
            {
                stock[b.Id] += arrivals[b.Id][d];
                cumIn[b.Id] += arrivals[b.Id][d];
                if (stock[b.Id] < 0) stock[b.Id] = 0; // a departure can never take more than is there
                if (b.WarehouseId == hub?.Id && stock[b.Id] <= b.ReorderPoint)
                {
                    var receipt = b.ReorderPoint + b.AverageDailyDemand * SimulationEngine.SupplierCoverDays - stock[b.Id];
                    stock[b.Id] += receipt;
                    cumIn[b.Id] += receipt;
                }
                var demand = DailyDemand(b, simTime, d, surgeScope.Contains(b.Id) ? surgePercent : 0);
                forecast[b.Id] += demand;
                cumDem[b.Id] += demand;
                var served = Math.Min(stock[b.Id], demand);
                lost[b.Id] += demand - served;
                stock[b.Id] -= served;
                if (stock[b.Id] < b.SafetyStock) breach[b.Id] ??= d;
                if (demand - served > 0.5m) stockout[b.Id] ??= d;
                // Units still required, on top of everything planned, to stay at or above safety stock up to this day.
                need[b.Id] = Math.Max(need[b.Id], b.SafetyStock - (b.Available + cumIn[b.Id] - cumDem[b.Id]));
            }

            if (hub is null || d + 1 >= horizon) continue;
            var committed = new Dictionary<Guid, decimal>();
            foreach (var (lane, dest) in routes)
            {
                if (!bySite.TryGetValue(dest, out var positions)) continue;
                var needs = positions
                    .Select(b =>
                    {
                        var position = stock[b.Id] + arrivals[b.Id].Skip(d + 1).Sum();
                        if (position > b.ReorderPoint) return (Balance: b, Qty: 0m);
                        var orderUpTo = b.ReorderPoint + Math.Ceiling(b.AverageDailyDemand * SimulationEngine.RegionalCoverDays);
                        var spare = byKey.TryGetValue((hub.Id, b.ProductId), out var h) ? stock[h.Id] - h.SafetyStock - committed.GetValueOrDefault(b.ProductId) : 0;
                        return (Balance: b, Qty: Math.Floor(Math.Min(orderUpTo - position, spare)));
                    })
                    .Where(n => n.Qty > 0)
                    .OrderBy(n => n.Balance.AverageDailyDemand > 0 ? stock[n.Balance.Id] / n.Balance.AverageDailyDemand : decimal.MaxValue)
                    .ToList();
                if (needs.Count == 0) continue;

                var truck = hubTrucks.Where(t => t.FreeFrom <= d).OrderByDescending(t => t.CapacityM3).ThenBy(t => t.Registration).FirstOrDefault();
                if (truck is null) continue;
                var capacity = truck.CapacityM3;
                var loaded = false;
                foreach (var (b, qty) in needs)
                {
                    var vol = net.Products.TryGetValue(b.ProductId, out var p) && p.UnitVolumeM3 > 0 ? p.UnitVolumeM3 : 0.001m;
                    var take = Math.Min(qty, Math.Floor(capacity / vol));
                    if (take <= 0) continue;
                    arrivals[b.Id][d + 1] += take;
                    capacity -= take * vol;
                    committed[b.ProductId] = committed.GetValueOrDefault(b.ProductId) + take;
                    var h = byKey[(hub.Id, b.ProductId)];
                    stock[h.Id] -= take;
                    loaded = true;
                }
                if (loaded) truck.FreeFrom = d + RoundTripDays(lane);
            }
        }

        return all.ToDictionary(b => b.Id, b => new PositionOutcome(b.Id, b.Available, inboundTotal[b.Id], Math.Round(forecast[b.Id], 1), breach[b.Id],
            stockout[b.Id], (int)Math.Round(lost[b.Id]), (int)Math.Ceiling(Math.Max(0, need[b.Id]))));
    }

    private sealed class TruckSlot(string registration, decimal capacityM3, int freeFrom)
    {
        public string Registration { get; } = registration;
        public decimal CapacityM3 { get; } = capacityM3;
        public int FreeFrom { get; set; } = freeFrom;
    }

    /// <summary>When each hub-based truck is first free for a nightly linehaul (day index), given today's fleet.</summary>
    private static List<TruckSlot> HubTruckAvailability(NetworkData net, Warehouse hub, DateTimeOffset simTime, ProjectionChanges? changes)
    {
        var byVehicle = net.OpenShipments.GroupBy(s => s.VehicleId).ToDictionary(g => g.Key, g => g.OrderByDescending(s => s.Eta).First());
        var slots = new List<TruckSlot>();
        foreach (var v in net.Vehicles.Where(v => v.HomeWarehouseId == hub.Id))
        {
            int free;
            if (byVehicle.TryGetValue(v.Id, out var s))
            {
                // Busy with a shipment: back at the hub after delivering (and driving back if it went elsewhere).
                var back = s.DestinationWarehouseId == hub.Id ? s.Eta
                    : s.Eta.AddHours((double)(net.Lanes.FirstOrDefault(l => l.Id == s.LaneId)?.TransitHours ?? 24));
                free = DayIndex(simTime, back);
            }
            else if (v.ReturnsAt is { } returns) free = DayIndex(simTime, returns);
            else free = v.CurrentWarehouseId == hub.Id ? 0 : 1;
            if (changes?.VehicleFreeFrom.TryGetValue(v.Id, out var taken) == true) free = Math.Max(free, taken);
            slots.Add(new TruckSlot(v.Registration, v.CapacityM3, free));
        }
        return slots;
    }
}
