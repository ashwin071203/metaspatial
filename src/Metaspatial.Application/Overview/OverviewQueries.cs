using Metaspatial.Application.Abstractions;
using Metaspatial.Application.Access;
using Metaspatial.Contracts.Overview;
using Metaspatial.Domain.Logistics;
using Microsoft.EntityFrameworkCore;

namespace Metaspatial.Application.Overview;

/// <summary>Executive KPIs. Every figure is computed from workspace records and carries its formula.</summary>
public sealed class OverviewQueries(IAppDbContext db, WorkspaceClock clock)
{
    public async Task<OverviewDto> GetAsync(CancellationToken ct)
    {
        var simTime = (await clock.GetAsync(ct)).Now;

        var stock = await db.InventoryBalances.AsNoTracking().GroupBy(_ => 1).Select(g => new
        {
            Value = g.Sum(b => b.OnHand * b.Product!.UnitCost),
            UsedM3 = g.Sum(b => b.OnHand * b.Product!.UnitVolumeM3),
            Positions = g.Count(),
            AtRisk = g.Count(b => b.OnHand - b.Reserved < b.SafetyStock),
            Demand = g.Sum(b => b.AverageDailyDemand),
            Available = g.Sum(b => b.OnHand - b.Reserved),
        }).SingleOrDefaultAsync(ct);

        var capacity = await db.Warehouses.SumAsync(w => (decimal?)w.CapacityM3, ct) ?? 0;
        var moving = await db.Shipments.CountAsync(s => s.Status == ShipmentStatus.InTransit || s.Status == ShipmentStatus.Delayed, ct);
        // Late: flagged delayed by the simulation, or (live) still on the road past its ETA.
        var delayed = await db.Shipments.CountAsync(s => s.Status == ShipmentStatus.Delayed || (s.Status == ShipmentStatus.InTransit && s.Eta < simTime), ct);
        var fleet = await db.Vehicles.CountAsync(ct);
        var fleetBusy = await db.Vehicles.CountAsync(v => v.Status == VehicleStatus.InTransit || v.Status == VehicleStatus.Loading, ct);

        var positions = stock?.Positions ?? 0;
        var riskPct = positions == 0 ? 0 : (decimal)(stock!.AtRisk) / positions;
        var util = capacity == 0 ? 0 : (stock?.UsedM3 ?? 0) / capacity;
        var onTime = moving == 0 ? 1 : (decimal)(moving - delayed) / moving;
        var cover = (stock?.Demand ?? 0) == 0 ? 0 : stock!.Available / stock.Demand;
        var fleetUtil = fleet == 0 ? 0 : (decimal)fleetBusy / fleet;

        return new OverviewDto(simTime,
        [
            new("inventory-value", "Inventory value", Math.Round(stock?.Value ?? 0, 0), "currency", "neutral",
                "Σ (on-hand units × unit cost) across all warehouses",
                "Book value of all stock currently held in the network, at landed unit cost.", "/inventory?sort=-value"),
            new("stockout-risk", "Stockout risk", Math.Round(riskPct, 4), "percent", riskPct > 0.15m ? "critical" : riskPct > 0.05m ? "warning" : "positive",
                "SKU-locations with available < safety stock ÷ all SKU-locations",
                "Share of stocking positions already below their safety buffer and exposed to a stockout.", "/inventory?status=atrisk"),
            new("warehouse-utilization", "Warehouse utilization", Math.Round(util, 4), "percent", util > 0.9m ? "warning" : "neutral",
                "Σ (on-hand units × unit volume m³) ÷ Σ warehouse capacity m³",
                "How full the network's storage is, by cubic volume.", "/twin"),
            new("days-of-cover", "Network days of cover", Math.Round(cover, 1), "days", cover < 10 ? "warning" : "positive",
                "Σ available units ÷ Σ average daily demand",
                "How many days current stock lasts at the present demand rate if nothing is replenished.", "/inventory"),
            new("on-time-shipments", "On-time shipments", Math.Round(onTime, 4), "percent", onTime < 0.9m ? "warning" : "positive",
                "In-transit shipments not delayed or past their ETA ÷ all in-transit shipments",
                "Share of moving shipments still on track for their committed ETA.", "/logistics"),
            new("fleet-utilization", "Fleet utilization", Math.Round(fleetUtil, 4), "percent", "neutral",
                "Vehicles loading or in transit ÷ total fleet",
                "Share of the fleet currently committed to a movement.", "/logistics"),
        ]);
    }
}
