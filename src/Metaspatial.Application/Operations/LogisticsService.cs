using Metaspatial.Application.Abstractions;
using Metaspatial.Application.Access;
using Metaspatial.Application.Simulation;
using Metaspatial.Contracts.Operations;
using Metaspatial.Contracts.Simulation;
using Metaspatial.Domain.Access;
using Metaspatial.Domain.Audit;
using Metaspatial.Domain.Common;
using Metaspatial.Domain.Inventory;
using Metaspatial.Domain.Logistics;
using Metaspatial.Domain.Network;
using Metaspatial.Domain.Simulation;
using Microsoft.EntityFrameworkCore;

namespace Metaspatial.Application.Operations;

/// <summary>Fleet, lanes and shipments, plus manual dispatch: planning a truck between two sites that the engine then runs.</summary>
public sealed class LogisticsService(IAppDbContext db, ITenantContext tenant, SimulationLocks locks, SimulationBaselines baselines,
    ISimulationNotifier notifier, IAuditLog audit, WorkspaceClock clock, Inventory.StockLedger ledger)
{
    public const int MaxLines = 20;
    public const double MaxDepartInHours = 48;
    private static readonly ShipmentStatus[] Queued = [ShipmentStatus.Planned, ShipmentStatus.Loading];

    private sealed record Context(bool IsLive, DateTimeOffset Now, Dictionary<Guid, Warehouse> Warehouses, Dictionary<Guid, Product> Products,
        Dictionary<Guid, TransportLane> Lanes, Dictionary<Guid, Vehicle> Vehicles, HashSet<Guid> ClosedLanes);

    private async Task<Context> LoadAsync(CancellationToken ct)
    {
        var wsId = tenant.RequireWorkspace();
        var time = await clock.GetAsync(ct);
        var now = time.Now;
        var closed = (await db.Disruptions.AsNoTracking()
            .Where(d => d.Kind == DisruptionKind.LaneClosure && d.LaneId != null && d.StartsAt <= now && d.EndsAt > now)
            .Select(d => d.LaneId!.Value).ToListAsync(ct)).ToHashSet();
        var lanes = await db.TransportLanes.AsNoTracking().ToDictionaryAsync(l => l.Id, ct);
        foreach (var l in lanes.Values.Where(l => l.IsDisrupted)) closed.Add(l.Id);
        return new Context(time.IsLive, now, await db.Warehouses.AsNoTracking().ToDictionaryAsync(w => w.Id, ct),
            await db.Products.AsNoTracking().ToDictionaryAsync(p => p.Id, ct), lanes,
            await db.Vehicles.AsNoTracking().ToDictionaryAsync(v => v.Id, ct), closed);
    }

    public async Task<LogisticsOverviewDto> OverviewAsync(CancellationToken ct)
    {
        var c = await LoadAsync(ct);
        var open = await db.Shipments.AsNoTracking().Include(s => s.Lines).Where(s => SimulationEngine.Open.Contains(s.Status))
            .OrderBy(s => s.PlannedDeparture).ToListAsync(ct);
        var recent = await db.Shipments.AsNoTracking().Include(s => s.Lines)
            .Where(s => s.Status == ShipmentStatus.Delivered || s.Status == ShipmentStatus.Cancelled)
            .OrderByDescending(s => s.DeliveredAt ?? s.PlannedDeparture).Take(30).ToListAsync(ct);
        var canManage = tenant.HasPermission(Permissions.LogisticsManage);
        var openIds = open.Select(s => s.Id).ToList();
        var tracking = await db.TrackingSessions.AsNoTracking().Where(t => openIds.Contains(t.ShipmentId)).ToDictionaryAsync(t => t.ShipmentId, ct);
        return new LogisticsOverviewDto(c.Now, Fleet(c, open, null),
            c.Lanes.Values.OrderBy(l => l.DistanceKm).Select(l => Lane(c, l, open)).ToList(),
            open.Select(s => ToDto(c, s, canManage, tracking.GetValueOrDefault(s.Id))).ToList(), recent.Select(s => ToDto(c, s, false)).ToList(), canManage, c.IsLive);
    }

    public async Task<DispatchOptionsDto> OptionsAsync(Guid warehouseId, CancellationToken ct)
    {
        var c = await LoadAsync(ct);
        var site = c.Warehouses.GetValueOrDefault(warehouseId) ?? throw new NotFoundException("Site not found.");
        var open = await db.Shipments.AsNoTracking().Include(s => s.Lines).Where(s => SimulationEngine.Open.Contains(s.Status)).ToListAsync(ct);
        var queued = QueuedUnits(open, warehouseId);
        var balances = await db.InventoryBalances.AsNoTracking().Where(b => b.WarehouseId == warehouseId).ToListAsync(ct);
        var stock = balances.Where(b => c.Products.ContainsKey(b.ProductId)).Select(b =>
            {
                var p = c.Products[b.ProductId];
                var q = queued.GetValueOrDefault(b.ProductId);
                return new DispatchableStockDto(p.Id, p.Sku, p.Name, p.Category.ToString(), b.Available, q, Math.Max(0, b.Available - q), p.UnitVolumeM3,
                    b.DaysOfCover ?? 0);
            })
            .OrderBy(s => s.Sku).ToList();
        var lanes = c.Lanes.Values.Where(l => l.OriginWarehouseId == warehouseId || l.DestinationWarehouseId == warehouseId)
            .OrderBy(l => l.DistanceKm).Select(l => Lane(c, l, open)).ToList();
        return new DispatchOptionsDto(site.Id, site.Code, Fleet(c, open, warehouseId).Where(v => v.Free).ToList(), stock, lanes);
    }

    /// <summary>
    /// Plans a shipment. The engine departs it at the planned time (if its lane is open), issuing stock then; a planned load
    /// is checked against stock not already promised to other planned departures from the same site.
    /// </summary>
    public async Task<LogisticsShipmentDto> DispatchAsync(DispatchRequest request, CancellationToken ct)
    {
        if (request.Lines is not { Count: > 0 }) throw new DomainException("Add at least one product line.");
        if (request.Lines.Count > MaxLines) throw new DomainException($"A dispatch can carry at most {MaxLines} product lines.");
        if (request.Lines.Any(l => l.Units <= 0)) throw new DomainException("Every line needs a positive quantity.");
        if (request.Lines.GroupBy(l => l.ProductId).Any(g => g.Count() > 1)) throw new DomainException("List each product once.");
        if (double.IsNaN(request.DepartInHours) || request.DepartInHours is < 0 or > MaxDepartInHours)
            throw new DomainException($"Departure must be within the next {MaxDepartInHours:0} hours.");
        if (request.OriginWarehouseId == request.DestinationWarehouseId) throw new DomainException("Origin and destination must differ.");

        var wsId = tenant.RequireWorkspace();
        using var _ = await locks.AcquireAsync(wsId, ct);
        var ws = await db.Workspaces.SingleAsync(w => w.Id == wsId, ct);
        var c = await LoadAsync(ct);
        var origin = c.Warehouses.GetValueOrDefault(request.OriginWarehouseId) ?? throw new DomainException("Unknown origin site.");
        var dest = c.Warehouses.GetValueOrDefault(request.DestinationWarehouseId) ?? throw new DomainException("Unknown destination site.");
        var lane = c.Lanes.Values.Where(l => (l.OriginWarehouseId == origin.Id && l.DestinationWarehouseId == dest.Id)
                                             || (l.OriginWarehouseId == dest.Id && l.DestinationWarehouseId == origin.Id))
                       .OrderBy(l => l.DistanceKm).FirstOrDefault()
                   ?? throw new DomainException($"There is no lane between {origin.Code} and {dest.Code}.");
        if (c.ClosedLanes.Contains(lane.Id)) throw new DomainException($"{lane.Corridor} is closed right now; dispatch once it reopens.");

        var open = await db.Shipments.AsNoTracking().Include(s => s.Lines).Where(s => SimulationEngine.Open.Contains(s.Status)).ToListAsync(ct);
        var vehicle = c.Vehicles.GetValueOrDefault(request.VehicleId) ?? throw new DomainException("Unknown vehicle.");
        if (vehicle.Status != VehicleStatus.Available || vehicle.CurrentWarehouseId != origin.Id)
            throw new DomainException($"{vehicle.Registration} is not standing free at {origin.Code}.");
        if (open.Any(s => Queued.Contains(s.Status) && s.VehicleId == vehicle.Id))
            throw new DomainException($"{vehicle.Registration} is already assigned to a planned shipment.");

        var queued = QueuedUnits(open, origin.Id);
        var balances = await db.InventoryBalances.AsNoTracking().Where(b => b.WarehouseId == origin.Id).ToDictionaryAsync(b => b.ProductId, ct);
        decimal volume = 0;
        foreach (var line in request.Lines)
        {
            var p = c.Products.GetValueOrDefault(line.ProductId) ?? throw new DomainException("Unknown product.");
            var free = (balances.GetValueOrDefault(p.Id)?.Available ?? 0) - queued.GetValueOrDefault(p.Id);
            if (line.Units > free)
                throw new DomainException($"{p.Sku}: only {Math.Max(0, free):N0} units at {origin.Code} are not already promised to a planned departure.");
            volume += p.UnitVolumeM3 * line.Units;
        }
        if (volume > vehicle.CapacityM3)
            throw new DomainException($"The load is {volume:0.0} m³; {vehicle.Registration} carries {vehicle.CapacityM3:0.0} m³.");

        var departure = c.Now.AddMinutes(Math.Round(request.DepartInHours * 60));
        var numbers = (await db.Shipments.Select(s => s.Number).ToListAsync(ct)).ToHashSet();
        var serial = 1000 + numbers.Count;
        string number;
        do number = $"SHP-{c.Now.ToOffset(DemandModel.Ist):yy}-{++serial}"; while (!numbers.Add(number));
        var shipment = new Shipment(ws.Id, number, origin.Id, dest.Id, lane.Id, vehicle.Id, departure, departure.AddHours((double)lane.TransitHours));
        foreach (var line in request.Lines) shipment.AddLine(line.ProductId, line.Units);
        db.Shipments.Add(shipment);

        var units = request.Lines.Sum(l => l.Units);
        var ev = new SimulationEvent(ws.Id, c.Now, SimulationEventKind.ShipmentPlanned, EventSeverity.Info,
            $"{number} planned {origin.Code} → {dest.Code}",
            $"{units:N0} units on {vehicle.Registration}, departing {departure.ToOffset(DemandModel.Ist):dd MMM HH:mm} IST · dispatched by {tenant.ActorName}.",
            origin.Id, shipment.Id);
        db.SimulationEvents.Add(ev);
        audit.Record("shipment.dispatch", "Shipment", shipment.Id.ToString(), AuditOutcome.Success,
            after: new { number, origin = origin.Code, destination = dest.Code, vehicle = vehicle.Registration, departure, units, volume, note = request.Note });
        await db.SaveChangesAsync(ct);
        await PublishAsync(ws, [ev], ct);
        open.Add(shipment);
        return ToDto(c, shipment, true);
    }

    public async Task<LogisticsShipmentDto> CancelAsync(Guid id, CancellationToken ct)
    {
        var wsId = tenant.RequireWorkspace();
        using var _ = await locks.AcquireAsync(wsId, ct);
        var ws = await db.Workspaces.SingleAsync(w => w.Id == wsId, ct);
        var shipment = await db.Shipments.Include(s => s.Lines).FirstOrDefaultAsync(s => s.Id == id, ct) ?? throw new NotFoundException("Shipment not found.");
        shipment.Cancel();
        var c = await LoadAsync(ct);
        var ev = new SimulationEvent(ws.Id, c.Now, SimulationEventKind.ShipmentCancelled, EventSeverity.Info,
            $"{shipment.Number} cancelled by dispatcher", $"Called off by {tenant.ActorName} before departure; no stock had moved.",
            shipment.OriginWarehouseId, shipment.Id);
        db.SimulationEvents.Add(ev);
        audit.Record("shipment.cancel", "Shipment", shipment.Id.ToString(), AuditOutcome.Success, after: new { shipment.Number });
        await db.SaveChangesAsync(ct);
        await PublishAsync(ws, [ev], ct);
        return ToDto(c, shipment, false);
    }

    // ── Live shipments: the dispatcher records departure and delivery ────────────────────────────────────

    /// <summary>
    /// Records that a planned shipment has left (live workspaces). Every line is issued from the origin's stock as a transfer
    /// out; if the origin no longer holds a line in full, nothing departs and the dispatcher is told which line is short.
    /// </summary>
    public async Task<LogisticsShipmentDto> DepartAsync(Guid id, CancellationToken ct)
    {
        var time = await clock.RequireLiveAsync(ct);
        var wsId = tenant.RequireWorkspace();
        using var _ = await locks.AcquireAsync(wsId, ct);
        var ws = await db.Workspaces.SingleAsync(w => w.Id == wsId, ct);
        var shipment = await db.Shipments.Include(s => s.Lines).FirstOrDefaultAsync(s => s.Id == id, ct) ?? throw new NotFoundException("Shipment not found.");
        if (!Queued.Contains(shipment.Status)) throw new DomainException($"{shipment.Number} has already left ({shipment.Status}).");
        var c = await LoadAsync(ct);
        if (c.ClosedLanes.Contains(shipment.LaneId)) throw new DomainException("The lane is closed right now.");
        var vehicle = await db.Vehicles.FirstAsync(v => v.Id == shipment.VehicleId, ct);
        var origin = c.Warehouses.GetValueOrDefault(shipment.OriginWarehouseId)?.Code ?? "?";

        var positions = new Dictionary<Guid, InventoryBalance>();
        foreach (var line in shipment.Lines)
        {
            var position = await ledger.PositionAsync(shipment.OriginWarehouseId, line.ProductId, ct);
            if (position.Available < line.Quantity)
                throw new DomainException($"{c.Products.GetValueOrDefault(line.ProductId)?.Sku ?? "?"}: {origin} has {position.Available:N0} units available, the shipment carries {line.Quantity:N0}. Record the stock or change the shipment first.");
            positions[line.ProductId] = position;
        }
        shipment.Dispatch(time.Now, (productId, qty) =>
        {
            ledger.Post(positions[productId], StockMovementKind.TransferOut, qty, time.Now, time.Now, shipment.Number, null, "Shipment", shipment.Id);
            return qty;
        });
        vehicle.Depart();
        var units = shipment.Lines.Sum(l => l.Quantity);
        var ev = new SimulationEvent(wsId, time.Now, SimulationEventKind.ShipmentDeparted, EventSeverity.Info,
            $"{shipment.Number} left {origin}", $"{units:N0} units on {vehicle.Registration}, ETA {shipment.Eta.ToOffset(DemandModel.Ist):dd MMM HH:mm} IST · recorded by {tenant.ActorName}.",
            shipment.OriginWarehouseId, shipment.Id);
        db.SimulationEvents.Add(ev);
        audit.Record("shipment.depart", "Shipment", shipment.Id.ToString(), AuditOutcome.Success,
            after: new { shipment.Number, departedAt = time.Now, shipment.Eta, units });
        await db.SaveChangesAsync(ct);
        await PublishAsync(ws, [ev], ct);
        return ToDto(await LoadAsync(ct), shipment, true);
    }

    /// <summary>Records that a shipment has arrived (live workspaces): its lines are received at the destination and the truck stands there.</summary>
    public async Task<LogisticsShipmentDto> DeliverAsync(Guid id, CancellationToken ct)
    {
        var time = await clock.RequireLiveAsync(ct);
        var wsId = tenant.RequireWorkspace();
        using var _ = await locks.AcquireAsync(wsId, ct);
        var ws = await db.Workspaces.SingleAsync(w => w.Id == wsId, ct);
        var shipment = await db.Shipments.Include(s => s.Lines).FirstOrDefaultAsync(s => s.Id == id, ct) ?? throw new NotFoundException("Shipment not found.");
        shipment.MarkDelivered(time.Now);
        foreach (var line in shipment.Lines)
        {
            var position = await ledger.PositionAsync(shipment.DestinationWarehouseId, line.ProductId, ct);
            ledger.Post(position, StockMovementKind.TransferIn, line.Quantity, time.Now, time.Now, shipment.Number, null, "Shipment", shipment.Id);
        }
        var vehicle = await db.Vehicles.FirstAsync(v => v.Id == shipment.VehicleId, ct);
        vehicle.Arrive(shipment.DestinationWarehouseId);
        var c = await LoadAsync(ct);
        var late = time.Now > shipment.Eta;
        var ev = new SimulationEvent(wsId, time.Now, SimulationEventKind.ShipmentDelivered, late ? EventSeverity.Warning : EventSeverity.Info,
            $"{shipment.Number} delivered at {Code(c, shipment.DestinationWarehouseId)}",
            $"{shipment.Lines.Sum(l => l.Quantity):N0} units received{(late ? $", {(time.Now - shipment.Eta).TotalHours:0.#} h after the ETA" : " on time")} · recorded by {tenant.ActorName}.",
            shipment.DestinationWarehouseId, shipment.Id);
        db.SimulationEvents.Add(ev);
        audit.Record("shipment.deliver", "Shipment", shipment.Id.ToString(), AuditOutcome.Success,
            after: new { shipment.Number, deliveredAt = time.Now, late });
        await db.SaveChangesAsync(ct);
        await PublishAsync(ws, [ev], ct);
        return ToDto(c, shipment, false);
    }

    // ── Helpers ───────────────────────────────────────────────────────────────────────────────────────────

    private static Dictionary<Guid, int> QueuedUnits(IEnumerable<Shipment> open, Guid originId) =>
        open.Where(s => Queued.Contains(s.Status) && s.OriginWarehouseId == originId).SelectMany(s => s.Lines)
            .GroupBy(l => l.ProductId).ToDictionary(g => g.Key, g => g.Sum(l => l.Quantity));

    private async Task PublishAsync(Domain.Tenancy.Workspace ws, IReadOnlyList<SimulationEvent> events, CancellationToken ct)
    {
        var baseline = await baselines.FindAsync(ws.Id, ct);
        await notifier.PublishAsync(ws.Id, new SimulationTickDto(SimulationService.ToState(ws, baseline?.SimulationTime),
            events.Select(SimulationService.ToDto).ToList()), ct);
    }

    private static List<FleetVehicleDto> Fleet(Context c, IReadOnlyList<Shipment> open, Guid? at)
    {
        var byVehicle = open.GroupBy(s => s.VehicleId).ToDictionary(g => g.Key, g => g.OrderBy(s => s.PlannedDeparture).First());
        return c.Vehicles.Values.Where(v => at is null || v.CurrentWarehouseId == at).OrderBy(v => v.Registration).Select(v =>
        {
            var sh = byVehicle.GetValueOrDefault(v.Id);
            var assignment = sh is not null
                ? $"{sh.Number} {Code(c, sh.OriginWarehouseId)} → {Code(c, sh.DestinationWarehouseId)}"
                : v.ReturnsAt is not null ? $"Returning to {Code(c, v.HomeWarehouseId)}" : null;
            var free = v.Status == VehicleStatus.Available && v.CurrentWarehouseId is not null && sh is null;
            return new FleetVehicleDto(v.Id, v.Registration, v.Type.ToString(), v.CapacityM3, v.CostPerKm, v.Status.ToString(),
                v.CurrentWarehouseId is { } w ? Code(c, w) : null, Code(c, v.HomeWarehouseId), v.ReturnsAt, assignment, free);
        }).ToList();
    }

    private static LaneSummaryDto Lane(Context c, TransportLane l, IReadOnlyList<Shipment> open)
    {
        var largest = c.Vehicles.Values.Count == 0 ? 0 : c.Vehicles.Values.Max(v => v.CostPerKm);
        return new LaneSummaryDto(l.Id, l.OriginWarehouseId, Code(c, l.OriginWarehouseId), l.DestinationWarehouseId, Code(c, l.DestinationWarehouseId),
            l.Corridor, l.DistanceKm, l.TransitHours, l.TollPerTrip, c.ClosedLanes.Contains(l.Id),
            open.Count(s => s.LaneId == l.Id && s.Status is ShipmentStatus.InTransit or ShipmentStatus.Delayed), l.TripCost(largest));
    }

    private static LogisticsShipmentDto ToDto(Context c, Shipment s, bool canManage, TrackingSession? tracking = null)
    {
        var vehicle = c.Vehicles.GetValueOrDefault(s.VehicleId);
        var onTheRoad = c.IsLive && canManage && s.Status is ShipmentStatus.InTransit or ShipmentStatus.Delayed;
        decimal value = 0, load = 0;
        foreach (var line in s.Lines)
            if (c.Products.TryGetValue(line.ProductId, out var p)) { value += p.UnitCost * line.Quantity; load += p.UnitVolumeM3 * line.Quantity; }
        var trip = vehicle is not null && c.Lanes.TryGetValue(s.LaneId, out var lane) ? lane.TripCost(vehicle.CostPerKm) : 0;
        return new LogisticsShipmentDto(s.Id, s.Number, Code(c, s.OriginWarehouseId), Code(c, s.DestinationWarehouseId), s.LaneId,
            vehicle?.Registration ?? "?", s.Status.ToString(), s.PlannedDeparture, s.DepartedAt, s.Eta, s.DeliveredAt, s.Lines.Sum(l => l.Quantity),
            Math.Round(value, 0), Math.Round(load, 2), vehicle is null || vehicle.CapacityM3 == 0 ? 0 : Math.Round(load / vehicle.CapacityM3, 3), trip,
            canManage && Queued.Contains(s.Status), c.IsLive && canManage && Queued.Contains(s.Status),
            onTheRoad, onTheRoad, tracking is null ? null : TrackingService.Status(tracking));
    }

    private static string Code(Context c, Guid warehouseId) => c.Warehouses.GetValueOrDefault(warehouseId)?.Code ?? "?";
}
