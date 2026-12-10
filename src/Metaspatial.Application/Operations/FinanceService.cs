using Metaspatial.Application.Abstractions;
using Metaspatial.Application.Access;
using Metaspatial.Application.Simulation;
using Metaspatial.Contracts.Operations;
using Metaspatial.Domain.Logistics;
using Metaspatial.Domain.Procurement;
using Microsoft.EntityFrameworkCore;

namespace Metaspatial.Application.Operations;

/// <summary>
/// The money view of the simulated run: what was bought and at what landed cost, what trucking cost, what stock-outs cost in
/// margin, and what inventory is tying up. The period runs from the simulation baseline to the current simulation time.
/// </summary>
public sealed class FinanceService(IAppDbContext db, ITenantContext tenant, SimulationBaselines baselines, ProcurementService procurement,
    WorkspaceClock clock)
{
    /// <summary>Annual cost of holding inventory (capital, storage, shrinkage) as a share of its value.</summary>
    public const decimal CarryingRatePerYear = 0.24m;

    public async Task<FinanceSummaryDto> SummaryAsync(CancellationToken ct)
    {
        var wsId = tenant.RequireWorkspace();
        var time = await clock.GetAsync(ct);
        var now = time.Now;
        var live = time.IsLive;
        var start = live ? time.CreatedAt : (await baselines.FindAsync(wsId, ct))?.SimulationTime ?? now;
        var lookups = await procurement.LookupsAsync(ct);
        var products = lookups.Products;
        var warehouses = lookups.Warehouses;

        // Procurement: orders placed in the period.
        var orders = await db.SupplierOrders.AsNoTracking().Where(o => o.OrderedAt >= start && o.OrderedAt <= now && o.Status != SupplierOrderStatus.Cancelled).ToListAsync(ct);
        var rfqNumbers = await db.Rfqs.AsNoTracking().Select(r => new { r.Id, r.Number }).ToDictionaryAsync(r => r.Id, r => r.Number, ct);
        var poDtos = orders.Select(o => ProcurementService.ToDto(o, now, products, lookups.Suppliers, warehouses, rfqNumbers)).ToList();
        var spend = orders.Sum(o => o.GoodsCost);
        var freight = orders.Sum(o => o.FreightCost);
        var variance = orders.Sum(o => o.TotalCost - o.Units * (products.GetValueOrDefault(o.ProductId)?.UnitCost ?? 0));

        var bySupplier = poDtos.GroupBy(p => p.SupplierName ?? "Unattributed")
            .Select(g => new SpendLineDto(g.First().SupplierCode ?? g.Key, g.Key, Math.Round(g.Sum(p => p.TotalCost), 0), g.Count()))
            .OrderByDescending(l => l.Amount).ToList();
        var byCategory = orders.GroupBy(o => products.GetValueOrDefault(o.ProductId)?.Category.ToString() ?? "Other")
            .Select(g => new SpendLineDto(g.Key, g.Key, Math.Round(g.Sum(o => o.TotalCost), 0), g.Count()))
            .OrderByDescending(l => l.Amount).ToList();

        // Transport: every departure in the period, plus the empty return leg when the truck ends away from home.
        var lanes = await db.TransportLanes.AsNoTracking().ToDictionaryAsync(l => l.Id, ct);
        var vehicles = await db.Vehicles.AsNoTracking().ToDictionaryAsync(v => v.Id, ct);
        var departed = await db.Shipments.AsNoTracking().Include(s => s.Lines)
            .Where(s => s.DepartedAt != null && s.DepartedAt >= start && s.DepartedAt <= now).ToListAsync(ct);
        var trips = departed.Where(s => lanes.ContainsKey(s.LaneId) && vehicles.ContainsKey(s.VehicleId)).Select(s =>
        {
            var lane = lanes[s.LaneId];
            var v = vehicles[s.VehicleId];
            // The simulation drives an empty truck home after an away delivery; in a live workspace that trip is recorded as its own shipment.
            var legs = live || v.HomeWarehouseId == s.DestinationWarehouseId ? 1 : 2;
            return (Lane: lane, Cost: lane.TripCost(v.CostPerKm) * legs);
        }).ToList();
        string Code(Guid id) => warehouses.GetValueOrDefault(id)?.Code ?? "?";
        var byLane = trips.GroupBy(t => t.Lane.Id)
            .Select(g => new SpendLineDto(g.Key.ToString(), $"{Code(g.First().Lane.OriginWarehouseId)} ↔ {Code(g.First().Lane.DestinationWarehouseId)}",
                Math.Round(g.Sum(t => t.Cost), 0), g.Count()))
            .OrderByDescending(l => l.Amount).ToList();

        // Inventory: on hand at cost, stock on the road, and margin lost to stock-outs.
        var balances = await db.InventoryBalances.AsNoTracking().ToListAsync(ct);
        var inTransit = await db.Shipments.AsNoTracking().Include(s => s.Lines)
            .Where(s => s.Status == ShipmentStatus.InTransit || s.Status == ShipmentStatus.Delayed).ToListAsync(ct);
        decimal Cost(Guid productId) => products.GetValueOrDefault(productId)?.UnitCost ?? 0;
        decimal Margin(Guid productId) => products.TryGetValue(productId, out var p) ? Math.Max(0, p.UnitPrice - p.UnitCost) : 0;
        var dailyRate = CarryingRatePerYear / 365m;
        var sites = balances.GroupBy(b => b.WarehouseId).Where(g => warehouses.ContainsKey(g.Key)).Select(g =>
        {
            var value = g.Sum(b => b.OnHand * Cost(b.ProductId));
            return new SiteInventoryDto(warehouses[g.Key].Code, warehouses[g.Key].Name, Math.Round(value, 0), Math.Round(value * dailyRate, 0),
                Math.Round(g.Sum(b => b.LostDemandUnits * Margin(b.ProductId)), 0));
        }).OrderByDescending(s => s.Value).ToList();
        var inventoryValue = sites.Sum(s => s.Value);
        var transitValue = Math.Round(inTransit.SelectMany(s => s.Lines).Sum(l => l.Quantity * Cost(l.ProductId)), 0);

        var kpis = new FinanceKpisDto(Math.Round(spend, 0), Math.Round(freight, 0), Math.Round(variance, 0), Math.Round(trips.Sum(t => t.Cost), 0),
            sites.Sum(s => s.LostMargin), inventoryValue, transitValue, Math.Round((inventoryValue + transitValue) * dailyRate, 0));

        return new FinanceSummaryDto(start, now, kpis, bySupplier, byCategory, byLane, sites,
            poDtos.OrderByDescending(p => p.OrderedAt).Take(50).ToList(),
            live ? LiveAssumptions : SimulatedAssumptions);
    }

    private static readonly string[] LiveAssumptions =
    [
        "All figures come from recorded purchase orders, shipments and stock, in the workspace currency.",
        "Period: from when the workspace was created until now.",
        "Procurement spend counts orders placed in the period (cancelled orders excluded) at goods cost; freight is shown separately. Landed-cost variance compares goods plus freight with standard cost.",
        "Transport cost is distance × the truck's cost per km plus tolls, per recorded departure.",
        "Lost margin needs unserved demand, which a live workspace does not record yet, so it shows zero.",
        $"Inventory is valued at standard cost; carrying cost uses {CarryingRatePerYear * 100:0}% a year.",
    ];

    private static readonly string[] SimulatedAssumptions =
            [
                "All figures are simulated and in the workspace currency.",
                "Period: from the simulation baseline to the current simulation time.",
                "Procurement spend counts orders placed in the period at goods cost; freight is shown separately. Landed-cost variance compares goods plus freight with standard cost.",
                "Transport cost is distance × the truck's cost per km plus tolls, per departure, with an empty return leg when the truck ends away from its home site.",
                "Lost margin is unserved demand × (selling price − standard cost).",
                $"Inventory is valued at standard cost; carrying cost uses {CarryingRatePerYear * 100:0}% a year.",
    ];
}
