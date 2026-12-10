using Metaspatial.Application.Network;
using Metaspatial.Application.Simulation;
using Metaspatial.Contracts.Scenarios;
using Metaspatial.Domain.Inventory;
using Metaspatial.Domain.Logistics;
using Metaspatial.Domain.Simulation;

namespace Metaspatial.Application.Scenarios;

/// <summary>
/// Runs a what-if: two detached copies of the same starting state are simulated over the horizon, one with only the
/// disruptions already in force (control) and one with the scenario's disruptions added (variant). Nothing is persisted.
/// </summary>
public static class ScenarioRunner
{
    public const int MaxEventsPerWorld = 150;

    private static readonly HashSet<SimulationEventKind> NotableInfo = [SimulationEventKind.DisruptionStarted, SimulationEventKind.DisruptionEnded];

    public static ScenarioResultDto Run(Guid workspaceId, CheckpointPayload start, EngineState.MasterData master, IReadOnlyList<DisruptionWindow> scenarioDisruptions,
        int horizonDays)
    {
        var existing = start.Disruptions.Select(d => d.ToWindow()).ToList();
        var control = RunWorld(EngineState.FromCheckpoint(workspaceId, start, master), existing, horizonDays);
        var variant = RunWorld(EngineState.FromCheckpoint(workspaceId, start, master), [.. existing, .. scenarioDisruptions], horizonDays);
        var sites = master.Warehouses.Values.OrderBy(w => w.Kind).ThenBy(w => w.Code)
            .Select(w => new ScenarioSiteDto(w.Id, w.Code, w.Name, w.Kind.ToString())).ToList();
        return new ScenarioResultDto(start.Time, start.Time.AddDays(horizonDays), sites, control, variant);
    }

    private static WorldResultDto RunWorld(EngineState state, IReadOnlyList<DisruptionWindow> windows, int horizonDays)
    {
        var start = state.Time;
        var dayEnds = Enumerable.Range(1, horizonDays).Select(d => start.AddDays(d)).ToList();
        var lostAtStart = state.Balances.GroupBy(b => b.WarehouseId).ToDictionary(g => g.Key, g => g.Sum(b => b.LostDemandUnits));
        var days = new List<DaySnapshotDto> { Snapshot(state, windows, 0, start, 0, 0, lostAtStart) };

        int dayDemand = 0, dayServed = 0, totalDemand = 0, totalServed = 0;
        decimal lostRevenue = 0, lostMargin = 0;
        var run = new EngineRun(state, windows)
        {
            ExtraBoundaries = dayEnds,
            OnDemand = (b, demand, served) =>
            {
                dayDemand += demand;
                dayServed += served;
                totalDemand += demand;
                totalServed += served;
                if (demand > served && state.Products.TryGetValue(b.ProductId, out var p))
                {
                    lostRevenue += (demand - served) * p.UnitPrice;
                    lostMargin += (demand - served) * (p.UnitPrice - p.UnitCost);
                }
            },
            OnBoundary = t =>
            {
                var day = days.Count;
                if (day > horizonDays || t != dayEnds[day - 1]) return;
                days.Add(Snapshot(state, windows, day, t, dayDemand, dayServed, lostAtStart));
                dayDemand = dayServed = 0;
            },
        };
        run.Run(start.AddDays(horizonDays));

        int Count(SimulationEventKind k) => run.Events.Count(e => e.Kind == k);
        var kpis = new WorldKpisDto(totalDemand, totalServed, totalDemand - totalServed,
            totalDemand == 0 ? 1 : Math.Round((decimal)totalServed / totalDemand, 4),
            Math.Round(lostRevenue, 0), Math.Round(lostMargin, 0),
            Count(SimulationEventKind.Stockout), Count(SimulationEventKind.ShipmentDelivered), Count(SimulationEventKind.ShipmentDelayed),
            Count(SimulationEventKind.LinehaulHeld), Count(SimulationEventKind.SupplierReceiptMissed),
            Math.Round(InventoryValue(state), 0));

        var events = run.Events
            .Where(e => e.Severity != EventSeverity.Info || NotableInfo.Contains(e.Kind))
            .OrderBy(e => e.OccurredAt).ThenBy(e => e.Kind).ThenBy(e => e.Title, StringComparer.Ordinal)
            .Take(MaxEventsPerWorld)
            .Select(e => new WorldEventDto(e.OccurredAt, e.Kind.ToString(), e.Severity.ToString(), e.Title, e.Detail, e.WarehouseId))
            .ToList();
        return new WorldResultDto(kpis, days, events);
    }


    /// <summary>Stock on hand plus stock on the road (issued from origin but not yet received), at cost.</summary>
    private static decimal InventoryValue(EngineState s)
    {
        decimal Cost(Guid productId) => s.Products.TryGetValue(productId, out var p) ? p.UnitCost : 0;
        var onHand = s.Balances.Sum(b => b.OnHand * Cost(b.ProductId));
        var onRoad = s.Shipments.Where(x => x.Status is ShipmentStatus.InTransit or ShipmentStatus.Delayed)
            .SelectMany(x => x.Lines).Sum(l => l.Quantity * Cost(l.ProductId));
        return onHand + onRoad;
    }
    private static DaySnapshotDto Snapshot(EngineState s, IReadOnlyList<DisruptionWindow> windows, int day, DateTimeOffset at, int demand, int served,
        IReadOnlyDictionary<Guid, int> lostAtStart)
    {
        var byWarehouse = s.Balances.ToLookup(b => b.WarehouseId);
        var sites = s.Warehouses.Values.OrderBy(w => w.Kind).ThenBy(w => w.Code).Select(w =>
        {
            var balances = byWarehouse[w.Id].ToList();
            var used = balances.Sum(b => s.Products.TryGetValue(b.ProductId, out var p) ? b.OnHand * p.UnitVolumeM3 : 0);
            var util = w.CapacityM3 == 0 ? 0 : used / w.CapacityM3;
            var stockouts = balances.Count(b => b.Status == StockStatus.Stockout);
            var critical = balances.Count(b => b.Status == StockStatus.Critical);
            return new SiteDayDto(w.Id, Math.Round(util, 4), balances.Sum(b => b.Available), critical, stockouts,
                WarehouseHealth.Classify(util, stockouts, critical), balances.Sum(b => b.LostDemandUnits) - lostAtStart.GetValueOrDefault(w.Id));
        }).ToList();
        var lanes = s.Lanes.Values.OrderBy(l => l.Id).Select(l => new LaneDayDto(l.Id,
            s.Shipments.Count(x => x.LaneId == l.Id && x.Status is ShipmentStatus.InTransit or ShipmentStatus.Delayed),
            windows.Any(w => w.Kind == DisruptionKind.LaneClosure && w.LaneId == l.Id && w.ActiveAt(at)))).ToList();
        return new DaySnapshotDto(day, at, demand, served, demand - served, sites, lanes);
    }
}
