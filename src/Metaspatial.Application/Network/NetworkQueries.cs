using Metaspatial.Application.Abstractions;
using Metaspatial.Application.Access;
using Metaspatial.Application.Inventory;
using Metaspatial.Contracts.Network;
using Metaspatial.Domain.Logistics;
using Metaspatial.Domain.Network;
using Metaspatial.Domain.Simulation;
using Microsoft.EntityFrameworkCore;

namespace Metaspatial.Application.Network;

public sealed class NetworkQueries(IAppDbContext db, WorkspaceClock clock)
{
    private static readonly ShipmentStatus[] Active = [ShipmentStatus.Planned, ShipmentStatus.Loading, ShipmentStatus.InTransit, ShipmentStatus.Delayed];

    /// <summary>Real time in a live workspace, the simulation clock otherwise.</summary>
    public async Task<DateTimeOffset> GetSimulationTimeAsync(CancellationToken ct) => (await clock.GetAsync(ct)).Now;

    public async Task<NetworkSnapshotDto> GetSnapshotAsync(CancellationToken ct)
    {
        var simTime = await GetSimulationTimeAsync(ct);
        var warehouses = await GetWarehouseSummariesAsync(null, ct);
        var shipments = await GetShipmentsAsync(s => Active.Contains(s.Status), simTime, ct);
        var lanes = await db.TransportLanes.AsNoTracking().OrderBy(l => l.DistanceKm).ToListAsync(ct);
        var vehicles = await db.Vehicles.AsNoTracking().OrderBy(v => v.Registration).ToListAsync(ct);
        var closed = (await db.Disruptions.AsNoTracking()
            .Where(d => d.Kind == DisruptionKind.LaneClosure && d.LaneId != null && d.StartsAt <= simTime && d.EndsAt > simTime)
            .Select(d => d.LaneId!.Value).ToListAsync(ct)).ToHashSet();

        return new NetworkSnapshotDto(simTime, warehouses,
            lanes.Select(l => new LaneDto(l.Id, l.OriginWarehouseId, l.DestinationWarehouseId, l.Corridor, l.DistanceKm, l.TransitHours,
                l.IsDisrupted || closed.Contains(l.Id), shipments.Count(s => s.LaneId == l.Id && s.Status is "InTransit" or "Delayed"))).ToList(),
            vehicles.Select(ToDto).ToList(),
            shipments);
    }

    public async Task<WarehouseDetailDto> GetWarehouseAsync(Guid warehouseId, CancellationToken ct)
    {
        var summary = (await GetWarehouseSummariesAsync(warehouseId, ct)).SingleOrDefault()
            ?? throw new NotFoundException("Warehouse not found.");
        var simTime = await GetSimulationTimeAsync(ct);

        var zones = await db.WarehouseZones.AsNoTracking().Where(z => z.WarehouseId == warehouseId).OrderBy(z => z.Code).ToListAsync(ct);
        var stockByCategory = await db.InventoryBalances.AsNoTracking()
            .Where(b => b.WarehouseId == warehouseId)
            .GroupBy(b => b.Product!.Category)
            .Select(g => new
            {
                Category = g.Key,
                UsedM3 = g.Sum(b => b.OnHand * b.Product!.UnitVolumeM3),
                Skus = g.Count(),
                AtRisk = g.Count(b => b.OnHand - b.Reserved < b.SafetyStock),
            })
            .ToListAsync(ct);

        var zoneDtos = zones.Select(z =>
        {
            var s = z.Category is { } c ? stockByCategory.FirstOrDefault(x => x.Category == c) : null;
            var used = s?.UsedM3 ?? 0;
            return new ZoneDto(z.Id, z.Code, z.Name, z.Kind.ToString(), z.Category?.ToString(), z.CapacityM3, Math.Round(used, 1),
                z.CapacityM3 == 0 ? 0 : Math.Round(used / z.CapacityM3, 4), s?.Skus ?? 0, s?.AtRisk ?? 0);
        }).ToList();

        var atRisk = await new InventoryQueries(db).QueryRows(b => b.WarehouseId == warehouseId && b.OnHand - b.Reserved <= b.ReorderPoint)
            .OrderBy(r => r.DaysOfCover ?? 9999).Take(12).ToListAsync(ct);

        var shipments = await GetShipmentsAsync(
            s => (s.OriginWarehouseId == warehouseId || s.DestinationWarehouseId == warehouseId) && Active.Contains(s.Status), simTime, ct);
        var vehicles = await db.Vehicles.AsNoTracking().Where(v => v.CurrentWarehouseId == warehouseId).OrderBy(v => v.Registration).ToListAsync(ct);

        return new WarehouseDetailDto(summary, zoneDtos, atRisk.Select(InventoryQueries.ToDto).ToList(),
            shipments.Where(s => s.DestinationWarehouseId == warehouseId).ToList(),
            shipments.Where(s => s.OriginWarehouseId == warehouseId).ToList(),
            vehicles.Select(ToDto).ToList());
    }

    private async Task<List<WarehouseSummaryDto>> GetWarehouseSummariesAsync(Guid? only, CancellationToken ct)
    {
        var query = db.Warehouses.AsNoTracking();
        if (only is { } id) query = query.Where(w => w.Id == id);
        var warehouses = await query.OrderBy(w => w.Kind).ThenBy(w => w.Code).ToListAsync(ct);

        var balances = db.InventoryBalances.AsNoTracking();
        if (only is { } oid) balances = balances.Where(b => b.WarehouseId == oid);
        var stats = await balances.GroupBy(b => b.WarehouseId).Select(g => new
        {
            WarehouseId = g.Key,
            UsedM3 = g.Sum(b => b.OnHand * b.Product!.UnitVolumeM3),
            Value = g.Sum(b => b.OnHand * b.Product!.UnitCost),
            Skus = g.Count(),
            Stockouts = g.Count(b => b.OnHand - b.Reserved <= 0),
            Critical = g.Count(b => b.OnHand - b.Reserved > 0 && b.OnHand - b.Reserved < b.SafetyStock),
            Low = g.Count(b => b.OnHand - b.Reserved >= b.SafetyStock && b.OnHand - b.Reserved <= b.ReorderPoint),
        }).ToDictionaryAsync(x => x.WarehouseId, ct);

        return warehouses.Select(w =>
        {
            stats.TryGetValue(w.Id, out var s);
            var used = s?.UsedM3 ?? 0;
            var util = w.CapacityM3 == 0 ? 0 : used / w.CapacityM3;
            var health = WarehouseHealth.Classify(util, s?.Stockouts ?? 0, s?.Critical ?? 0);
            return new WarehouseSummaryDto(w.Id, w.Code, w.Name, w.City, w.Kind.ToString(), w.Latitude, w.Longitude, w.CapacityM3,
                Math.Round(used, 1), Math.Round(util, 4), Math.Round(s?.Value ?? 0, 0), s?.Skus ?? 0, s?.Low ?? 0, s?.Critical ?? 0,
                s?.Stockouts ?? 0, w.DockCount, health);
        }).ToList();
    }

    private async Task<List<ShipmentDto>> GetShipmentsAsync(System.Linq.Expressions.Expression<Func<Shipment, bool>> filter,
        DateTimeOffset simTime, CancellationToken ct)
    {
        var shipments = await db.Shipments.AsNoTracking().Where(filter).OrderBy(s => s.Eta).ToListAsync(ct);
        if (shipments.Count == 0) return [];
        var ids = shipments.Select(s => s.Id).ToList();
        var lineStats = await db.ShipmentLines.AsNoTracking().Where(l => ids.Contains(l.ShipmentId))
            .Join(db.Products, l => l.ProductId, p => p.Id, (l, p) => new { l.ShipmentId, l.Quantity, p.UnitCost, p.UnitVolumeM3 })
            .GroupBy(x => x.ShipmentId)
            .Select(g => new { Id = g.Key, Units = g.Sum(x => x.Quantity), Value = g.Sum(x => x.Quantity * x.UnitCost), M3 = g.Sum(x => x.Quantity * x.UnitVolumeM3) })
            .ToDictionaryAsync(x => x.Id, ct);
        var vehicleIds = shipments.Select(s => s.VehicleId).Distinct().ToList();
        var regs = await db.Vehicles.AsNoTracking().Where(v => vehicleIds.Contains(v.Id)).ToDictionaryAsync(v => v.Id, v => v.Registration, ct);

        var gps = await db.TrackingSessions.AsNoTracking().Where(t => ids.Contains(t.ShipmentId)).ToDictionaryAsync(t => t.ShipmentId, ct);

        return shipments.Select(s =>
        {
            lineStats.TryGetValue(s.Id, out var ls);
            return new ShipmentDto(s.Id, s.Number, s.OriginWarehouseId, s.DestinationWarehouseId, s.LaneId, s.VehicleId,
                regs.GetValueOrDefault(s.VehicleId, "—"), s.Status.ToString(), s.DepartedAt, s.Eta, Math.Round(s.ProgressAt(simTime), 4),
                ls?.Units ?? 0, Math.Round(ls?.Value ?? 0, 0), Math.Round(ls?.M3 ?? 0, 2),
                gps.TryGetValue(s.Id, out var t) ? Operations.TrackingService.Fix(t) : null);
        }).ToList();
    }

    private static VehicleDto ToDto(Vehicle v) =>
        new(v.Id, v.Registration, v.Type.ToString(), v.CapacityM3, v.CostPerKm, v.Status.ToString(), v.CurrentWarehouseId, v.HomeWarehouseId);
}

public static class WarehouseHealth
{
    public const decimal CriticalUtilization = 0.95m;
    public const decimal WarningUtilization = 0.85m;

    public static string Classify(decimal utilization, int stockouts, int critical) =>
        stockouts > 0 || utilization >= CriticalUtilization ? "critical"
        : critical > 0 || utilization >= WarningUtilization ? "warning"
        : "healthy";
}
