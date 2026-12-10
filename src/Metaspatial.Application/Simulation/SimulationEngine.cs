using Metaspatial.Application.Abstractions;
using Metaspatial.Domain.Inventory;
using Metaspatial.Domain.Logistics;
using Metaspatial.Domain.Network;
using Metaspatial.Domain.Procurement;
using Metaspatial.Domain.Simulation;
using Metaspatial.Domain.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace Metaspatial.Application.Simulation;

/// <summary>
/// Advances a workspace's live simulation: loads the operational state as tracked entities, runs <see cref="EngineRun"/>
/// over it, and saves. Scenario branches run the same loop over a detached copy (see <see cref="EngineState.FromCheckpoint"/>).
/// <para>
/// The baseline replenishment policy is intentionally simple — one truck per lane per night, volume-capped, triggered
/// only at the reorder point and blind to demand surges — so stock-outs still emerge. Improving on it (expedites,
/// transfers, re-routing, procurement) is the job of the decision layer.
/// </para>
/// </summary>
public sealed class SimulationEngine(IAppDbContext db)
{
    /// <summary>Events are resolved in steps of at most this size so that their order is realistic.</summary>
    public static readonly TimeSpan MaxStep = TimeSpan.FromHours(1);

    /// <summary>Standing supplier deliveries land at the hub at 06:00 IST every day.</summary>
    public static readonly TimeSpan SupplierReceiptUtc = TimeSpan.FromMinutes(30);

    /// <summary>The scheduled hub → regional DC linehaul leaves at 20:00 IST every night.</summary>
    public static readonly TimeSpan LinehaulUtc = TimeSpan.FromHours(14.5);

    /// <summary>Order-up-to cover (days of demand above the reorder point) for standing supplier receipts.</summary>
    public const int SupplierCoverDays = 14;

    /// <summary>Order-up-to cover (days of demand above the reorder point) for regional replenishment by linehaul.</summary>
    public const int RegionalCoverDays = 4;

    internal static readonly ShipmentStatus[] Open = [ShipmentStatus.Planned, ShipmentStatus.Loading, ShipmentStatus.InTransit, ShipmentStatus.Delayed];

    public async Task<IReadOnlyList<SimulationEvent>> AdvanceAsync(Workspace ws, DateTimeOffset to, CancellationToken ct)
    {
        if (to <= ws.SimulationTime) return [];

        var state = await EngineState.LoadLiveAsync(db, ws.Id, ws.SimulationTime, ct);
        var disruptions = await db.Disruptions.AsNoTracking().Where(d => d.EndsAt >= ws.SimulationTime).ToListAsync(ct);
        var run = new EngineRun(state, disruptions.Select(d => d.ToWindow()));
        run.Run(to);

        ws.AdvanceClock(to);
        db.InventoryBalances.AddRange(run.CreatedBalances);
        db.Shipments.AddRange(run.CreatedShipments);
        db.SimulationEvents.AddRange(run.Events);
        await db.SaveChangesAsync(ct);
        return run.Events.OrderBy(e => e.OccurredAt).ToList();
    }
}

/// <summary>
/// Everything the engine reads and mutates for one workspace at one moment. Live runs load it as tracked entities;
/// scenario branches build independent detached copies from a checkpoint so two worlds can run side by side.
/// </summary>
public sealed class EngineState
{
    public required Guid WorkspaceId { get; init; }
    public required DateTimeOffset Time { get; set; }
    public required IReadOnlyDictionary<Guid, Warehouse> Warehouses { get; init; }
    public required IReadOnlyDictionary<Guid, Product> Products { get; init; }
    public required IReadOnlyDictionary<Guid, TransportLane> Lanes { get; init; }
    public required List<InventoryBalance> Balances { get; init; }
    public required Dictionary<Guid, Vehicle> Vehicles { get; init; }
    /// <summary>Open shipments (planned, loading, in transit or delayed). Closed ones stay in the list once closed during a run.</summary>
    public required List<Shipment> Shipments { get; init; }
    public required List<SupplierOrder> Orders { get; init; }
    public required HashSet<string> ShipmentNumbers { get; init; }

    public static async Task<EngineState> LoadLiveAsync(IAppDbContext db, Guid workspaceId, DateTimeOffset time, CancellationToken ct) => new()
    {
        WorkspaceId = workspaceId,
        Time = time,
        Warehouses = await db.Warehouses.AsNoTracking().ToDictionaryAsync(w => w.Id, ct),
        Products = await db.Products.AsNoTracking().ToDictionaryAsync(p => p.Id, ct),
        Lanes = await db.TransportLanes.AsNoTracking().ToDictionaryAsync(l => l.Id, ct),
        // Stable order: ties (e.g. equally urgent positions on a linehaul) must break the same way in every run.
        Balances = await db.InventoryBalances.OrderBy(b => b.Id).ToListAsync(ct),
        Vehicles = await db.Vehicles.ToDictionaryAsync(v => v.Id, ct),
        Shipments = await db.Shipments.Include(s => s.Lines).Where(s => SimulationEngine.Open.Contains(s.Status)).OrderBy(s => s.Id).ToListAsync(ct),
        Orders = await db.SupplierOrders.Where(o => o.Status == SupplierOrderStatus.Open).OrderBy(o => o.Id).ToListAsync(ct),
        ShipmentNumbers = (await db.Shipments.Select(s => s.Number).ToListAsync(ct)).ToHashSet(),
    };

    /// <summary>Master data shared (read-only) by detached branches.</summary>
    public sealed record MasterData(IReadOnlyDictionary<Guid, Warehouse> Warehouses, IReadOnlyDictionary<Guid, Product> Products,
        IReadOnlyDictionary<Guid, TransportLane> Lanes, IReadOnlyList<Vehicle> VehicleTemplates, IReadOnlyCollection<string> ShipmentNumbers)
    {
        public static async Task<MasterData> LoadAsync(IAppDbContext db, CancellationToken ct) => new(
            await db.Warehouses.AsNoTracking().ToDictionaryAsync(w => w.Id, ct),
            await db.Products.AsNoTracking().ToDictionaryAsync(p => p.Id, ct),
            await db.TransportLanes.AsNoTracking().ToDictionaryAsync(l => l.Id, ct),
            await db.Vehicles.AsNoTracking().ToListAsync(ct),
            await db.Shipments.AsNoTracking().Select(s => s.Number).ToListAsync(ct));
    }

    /// <summary>Builds a detached, independent copy of the operational state captured in a checkpoint.</summary>
    public static EngineState FromCheckpoint(Guid workspaceId, CheckpointPayload p, MasterData master)
    {
        var vehicleStates = p.Vehicles.ToDictionary(v => v.Id);
        var vehicles = new Dictionary<Guid, Vehicle>();
        foreach (var template in master.VehicleTemplates)
        {
            var v = template.Detach();
            if (vehicleStates.TryGetValue(v.Id, out var s)) v.Restore(s.Status, s.CurrentWarehouseId, s.ReturnsAt);
            vehicles[v.Id] = v;
        }
        return new EngineState
        {
            WorkspaceId = workspaceId,
            Time = p.Time,
            Warehouses = master.Warehouses,
            Products = master.Products,
            Lanes = master.Lanes,
            Balances = p.Balances.Select(b => b.ToEntity(workspaceId)).ToList(),
            Vehicles = vehicles,
            Shipments = p.Shipments.Select(s => s.ToEntity(workspaceId)).ToList(),
            Orders = p.Orders.Select(o => o.ToEntity(workspaceId)).ToList(),
            ShipmentNumbers = master.ShipmentNumbers.ToHashSet(),
        };
    }
}

/// <summary>
/// The simulation loop over one <see cref="EngineState"/>: shipment departures and deliveries, vehicle return trips, standing
/// supplier receipts at the hub, the nightly hub → DC linehaul, customer demand at every stocking position, and disruptions.
/// Deterministic for a given start state, disruption set and end time, regardless of how the clock is stepped.
/// </summary>
public sealed class EngineRun
{
    private readonly EngineState s;
    private readonly List<DisruptionWindow> windows;
    private readonly Dictionary<(Guid, Guid), InventoryBalance> byPosition;
    private int serial;

    public EngineRun(EngineState state, IEnumerable<DisruptionWindow> disruptions)
    {
        s = state;
        windows = disruptions.Where(w => w.EndsAt > w.StartsAt).OrderBy(w => w.StartsAt).ThenBy(w => w.Id).ToList();
        byPosition = s.Balances.ToDictionary(b => (b.WarehouseId, b.ProductId));
        serial = 1000 + s.ShipmentNumbers.Count;
    }

    public List<SimulationEvent> Events { get; } = [];
    public List<InventoryBalance> CreatedBalances { get; } = [];
    public List<Shipment> CreatedShipments { get; } = [];

    /// <summary>Called for each stocking position with (balance, units demanded, units served) every interval with demand.</summary>
    public Action<InventoryBalance, int, int>? OnDemand { get; init; }
    /// <summary>Called after everything at the end of an interval has been resolved.</summary>
    public Action<DateTimeOffset>? OnBoundary { get; init; }
    /// <summary>Additional times the loop must stop at (e.g. daily snapshots in a scenario).</summary>
    public IReadOnlyCollection<DateTimeOffset> ExtraBoundaries { get; init; } = [];

    private string Code(Guid warehouseId) => s.Warehouses.TryGetValue(warehouseId, out var w) ? w.Code : "?";
    private string LaneName(Guid laneId) => s.Lanes.TryGetValue(laneId, out var l) ? $"{Code(l.OriginWarehouseId)} ⇄ {Code(l.DestinationWarehouseId)}" : "lane";

    private void Emit(DateTimeOffset at, SimulationEventKind kind, EventSeverity severity, string title, string? detail = null,
        Guid? warehouseId = null, Guid? shipmentId = null, Guid? productId = null) =>
        Events.Add(new SimulationEvent(s.WorkspaceId, at, kind, severity, title, detail, warehouseId, shipmentId, productId));

    private string NextNumber()
    {
        string n;
        do n = $"SHP-{s.Time:yy}-{++serial}"; while (!s.ShipmentNumbers.Add(n));
        return n;
    }

    private bool LaneClosed(Guid laneId, DateTimeOffset at) =>
        windows.Any(w => w.Kind == DisruptionKind.LaneClosure && w.LaneId == laneId && w.ActiveAt(at));

    private DisruptionWindow? SupplierDelay(Guid hubId, DateTimeOffset at) =>
        windows.FirstOrDefault(w => w.Kind == DisruptionKind.SupplierDelay && (w.WarehouseId is null || w.WarehouseId == hubId) && w.ActiveAt(at));

    private decimal DemandFactor(InventoryBalance b, DateTimeOffset at)
    {
        var factor = 1m;
        foreach (var w in windows)
        {
            if (w.Kind != DisruptionKind.DemandSpike || !w.ActiveAt(at)) continue;
            if (w.WarehouseId is { } wh && wh != b.WarehouseId) continue;
            if (w.Category is { } c && (!s.Products.TryGetValue(b.ProductId, out var p) || p.Category != c)) continue;
            factor *= 1 + w.Percent / 100m;
        }
        return factor;
    }

    /// <summary>Advances the state to <paramref name="to"/>.</summary>
    public void Run(DateTimeOffset to)
    {
        // Time is advanced in intervals that end exactly at the next thing that happens (a departure, an arrival, a truck
        // getting home, a scheduled receipt or linehaul, a disruption starting or ending), so no event ever falls inside an
        // interval. Each interval applies its customer demand first, then the events at its end. Disruption edges are handled
        // at the start of the interval that begins at them, which every point in time is exactly once across calls.
        var t = s.Time;
        Returns(t);
        Depart(t, since: t);
        Deliver(t);
        ReceiveOrders(t);
        while (t < to)
        {
            DisruptionEdges(t);
            var next = NextBoundary(t, to);
            var statusBefore = s.Balances.ToDictionary(b => b.Id, b => b.Status);

            foreach (var b in s.Balances)
            {
                var units = DemandModel.UnitsBetween(b.Id, b.AverageDailyDemand * DemandFactor(b, t), t, next);
                if (units <= 0) continue;
                var served = b.ConsumeDemand(units);
                OnDemand?.Invoke(b, units, served);
            }
            Returns(next);
            SupplierReceipts(t, next);
            Linehauls(t, next);
            Depart(next, since: t);
            Deliver(next);
            ReceiveOrders(next);
            StockTransitions(statusBefore, next);
            t = next;
            s.Time = t;
            OnBoundary?.Invoke(t);
        }
        s.Time = to;
    }

    private DateTimeOffset NextBoundary(DateTimeOffset from, DateTimeOffset limit)
    {
        var next = limit - from > SimulationEngine.MaxStep ? from + SimulationEngine.MaxStep : limit;
        void Consider(DateTimeOffset? at) { if (at is { } a && a > from && a < next) next = a; }
        foreach (var sh in s.Shipments)
        {
            if (sh.Status is ShipmentStatus.Planned or ShipmentStatus.Loading) Consider(sh.PlannedDeparture);
            else if (sh.Status is ShipmentStatus.InTransit or ShipmentStatus.Delayed) Consider(sh.Eta);
        }
        foreach (var v in s.Vehicles.Values) Consider(v.ReturnsAt);
        foreach (var o in s.Orders.Where(o => o.Status == SupplierOrderStatus.Open)) Consider(o.ExpectedArrival);
        foreach (var w in windows) { Consider(w.StartsAt); Consider(w.EndsAt); }
        foreach (var x in ExtraBoundaries) Consider(x);
        foreach (var daily in new[] { SimulationEngine.SupplierReceiptUtc, SimulationEngine.LinehaulUtc })
        {
            var today = new DateTimeOffset(from.UtcDateTime.Date, TimeSpan.Zero) + daily;
            Consider(today > from ? today : today.AddDays(1));
        }
        return next;
    }

    private void DisruptionEdges(DateTimeOffset at)
    {
        foreach (var w in windows.Where(w => w.StartsAt == at))
        {
            var until = $"until {w.EndsAt.ToOffset(DemandModel.Ist):dd MMM HH:mm} IST";
            switch (w.Kind)
            {
                case DisruptionKind.LaneClosure:
                    var lane = s.Lanes.GetValueOrDefault(w.LaneId!.Value);
                    Emit(at, SimulationEventKind.DisruptionStarted, EventSeverity.Critical, $"Lane closed · {LaneName(w.LaneId.Value)}",
                        $"{w.Label}. No departures on this lane {until}.", lane?.DestinationWarehouseId);
                    // Trucks already on the road are stuck until the lane reopens.
                    foreach (var sh in s.Shipments.Where(x => x.LaneId == w.LaneId && x.Status is ShipmentStatus.InTransit or ShipmentStatus.Delayed && x.Eta > at))
                    {
                        sh.MarkDelayed(sh.Eta + (w.EndsAt - at));
                        Emit(at, SimulationEventKind.ShipmentDelayed, EventSeverity.Warning, $"{sh.Number} delayed by the closure",
                            $"New ETA {sh.Eta.ToOffset(DemandModel.Ist):dd MMM HH:mm} IST.", sh.DestinationWarehouseId, sh.Id);
                    }
                    break;
                case DisruptionKind.SupplierDelay:
                    Emit(at, SimulationEventKind.DisruptionStarted, EventSeverity.Warning,
                        $"Supplier delay{(w.WarehouseId is { } h ? $" at {Code(h)}" : "")}", $"{w.Label}. Standing receipts are suspended {until}.", w.WarehouseId);
                    break;
                case DisruptionKind.DemandSpike:
                    var scope = string.Join(" · ", new[] { w.Category?.ToString(), w.WarehouseId is { } wh ? Code(wh) : null }.Where(x => x is not null));
                    Emit(at, SimulationEventKind.DisruptionStarted, EventSeverity.Warning,
                        $"Demand spike +{w.Percent:0}%{(scope.Length > 0 ? $" · {scope}" : " network-wide")}", $"{w.Label}, {until}.", w.WarehouseId);
                    break;
            }
        }
        foreach (var w in windows.Where(w => w.EndsAt == at))
            Emit(at, SimulationEventKind.DisruptionEnded, EventSeverity.Info, $"Disruption over · {w.Label}",
                w.Kind == DisruptionKind.LaneClosure ? $"{LaneName(w.LaneId!.Value)} is open again." : null,
                w.Kind == DisruptionKind.LaneClosure ? s.Lanes.GetValueOrDefault(w.LaneId!.Value)?.DestinationWarehouseId : w.WarehouseId);
    }

    // Departs everything due by `at` whose truck is ready and whose lane is open. Intervals end at every planned departure,
    // vehicle return and disruption edge, so a shipment leaves on schedule or the moment its truck or lane becomes free.
    private void Depart(DateTimeOffset at, DateTimeOffset since)
    {
        foreach (var sh in s.Shipments.Where(x => x.Status is ShipmentStatus.Planned or ShipmentStatus.Loading && x.PlannedDeparture <= at)
                     .OrderBy(x => x.PlannedDeparture).ToList())
        {
            if (LaneClosed(sh.LaneId, at))
            {
                if (sh.PlannedDeparture > since) // announce once, when it falls due
                    Emit(sh.PlannedDeparture, SimulationEventKind.ShipmentHeld, EventSeverity.Warning, $"{sh.Number} held — lane closed",
                        $"{Code(sh.OriginWarehouseId)} → {Code(sh.DestinationWarehouseId)} waits for the lane to reopen.", sh.OriginWarehouseId, sh.Id);
                continue;
            }
            var vehicle = s.Vehicles.GetValueOrDefault(sh.VehicleId);
            if (vehicle is null || vehicle.Status is not (VehicleStatus.Available or VehicleStatus.Loading)) continue; // waits for its truck
            var shortfall = sh.Dispatch(at, (productId, qty) =>
                byPosition.TryGetValue((sh.OriginWarehouseId, productId), out var b) ? b.Issue(qty) : 0);
            var route = $"{Code(sh.OriginWarehouseId)} → {Code(sh.DestinationWarehouseId)}";
            if (sh.Status == ShipmentStatus.Cancelled)
            {
                Emit(at, SimulationEventKind.ShipmentCancelled, EventSeverity.Warning, $"{sh.Number} cancelled — no stock to load",
                    $"{route}: origin had none of the planned SKUs available.", sh.OriginWarehouseId, sh.Id);
                continue;
            }
            vehicle.Depart();
            Emit(at, SimulationEventKind.ShipmentDeparted, EventSeverity.Info, $"{sh.Number} departed {route}",
                $"{sh.Lines.Sum(l => l.Quantity):N0} units on {vehicle.Registration}; ETA {sh.Eta.ToOffset(DemandModel.Ist):dd MMM HH:mm} IST.",
                sh.OriginWarehouseId, sh.Id);
            if (shortfall > 0)
                Emit(at, SimulationEventKind.ShipmentShortShipped, EventSeverity.Warning, $"{sh.Number} short-shipped by {shortfall:N0} units",
                    $"{Code(sh.OriginWarehouseId)} could not cover the full planned load.", sh.OriginWarehouseId, sh.Id);
        }
    }

    private InventoryBalance Position(Guid warehouseId, Guid productId)
    {
        if (byPosition.TryGetValue((warehouseId, productId), out var b)) return b;
        b = new InventoryBalance(s.WorkspaceId, warehouseId, productId, 0, 0, 0, 0);
        s.Balances.Add(b);
        CreatedBalances.Add(b);
        byPosition[(warehouseId, productId)] = b;
        return b;
    }

    private void Deliver(DateTimeOffset until)
    {
        foreach (var sh in s.Shipments.Where(x => x.Status is ShipmentStatus.InTransit or ShipmentStatus.Delayed && x.Eta <= until)
                     .OrderBy(x => x.Eta).ToList())
        {
            sh.MarkDelivered(sh.Eta);
            foreach (var line in sh.Lines) Position(sh.DestinationWarehouseId, line.ProductId).Receive(line.Quantity);
            if (s.Vehicles.TryGetValue(sh.VehicleId, out var v))
            {
                v.Arrive(sh.DestinationWarehouseId);
                // Away from home: drive back empty, taking the lane's transit time.
                if (v.HomeWarehouseId != sh.DestinationWarehouseId && s.Lanes.TryGetValue(sh.LaneId, out var lane))
                    v.BeginReturn(sh.Eta.AddHours((double)lane.TransitHours));
            }
            Emit(sh.Eta, SimulationEventKind.ShipmentDelivered, EventSeverity.Info, $"{sh.Number} delivered to {Code(sh.DestinationWarehouseId)}",
                $"{sh.Lines.Sum(l => l.Quantity):N0} units received from {Code(sh.OriginWarehouseId)}.", sh.DestinationWarehouseId, sh.Id);
        }
    }

    // Spot purchases from approved proposals, delivered by the supplier straight to the site.
    private void ReceiveOrders(DateTimeOffset until)
    {
        foreach (var o in s.Orders.Where(o => o.Status == SupplierOrderStatus.Open && o.ExpectedArrival <= until).OrderBy(o => o.ExpectedArrival).ToList())
        {
            Position(o.WarehouseId, o.ProductId).Receive(o.Units);
            o.MarkReceived(o.ExpectedArrival);
            var sku = s.Products.TryGetValue(o.ProductId, out var p) ? p.Sku : "?";
            var source = o.SupplierId is null ? "a spot purchase" : "an RFQ award";
            if (o.IsLate)
                Emit(o.ExpectedArrival, SimulationEventKind.SupplierReceipt, EventSeverity.Warning,
                    $"{o.Number} received late at {Code(o.WarehouseId)}",
                    $"{o.Units:N0} × {sku} from {source}, {(o.ExpectedArrival - o.PromisedArrival).TotalHours:0} h after the promised {o.PromisedArrival.ToOffset(DemandModel.Ist):dd MMM HH:mm} IST.",
                    o.WarehouseId, productId: o.ProductId);
            else
                Emit(o.ExpectedArrival, SimulationEventKind.SupplierReceipt, EventSeverity.Info,
                    $"{o.Number} received at {Code(o.WarehouseId)}", $"{o.Units:N0} × {sku} from {source}.", o.WarehouseId, productId: o.ProductId);
        }
    }

    private static IEnumerable<DateTimeOffset> DailyAt(TimeSpan utcTimeOfDay, DateTimeOffset from, DateTimeOffset until)
    {
        for (var day = from.UtcDateTime.Date; day <= until.UtcDateTime.Date; day = day.AddDays(1))
        {
            var at = new DateTimeOffset(day, TimeSpan.Zero) + utcTimeOfDay;
            if (at > from && at <= until) yield return at;
        }
    }

    private void SupplierReceipts(DateTimeOffset from, DateTimeOffset until)
    {
        foreach (var at in DailyAt(SimulationEngine.SupplierReceiptUtc, from, until))
        foreach (var hub in s.Warehouses.Values.Where(w => w.Kind == WarehouseKind.Hub).OrderBy(w => w.Code))
        {
            var due = s.Balances.Where(b => b.WarehouseId == hub.Id && b.Available <= b.ReorderPoint)
                .Select(b => (Balance: b, Qty: b.ReorderPoint + (int)Math.Ceiling(b.AverageDailyDemand * SimulationEngine.SupplierCoverDays) - b.OnHand))
                .Where(x => x.Qty > 0).ToList();
            if (due.Count == 0) continue;
            if (SupplierDelay(hub.Id, at) is { } delay)
            {
                Emit(at, SimulationEventKind.SupplierReceiptMissed, EventSeverity.Warning, $"Supplier receipt missed at {hub.Code}",
                    $"{due.Count} SKUs ({due.Sum(x => x.Qty):N0} units) not delivered: {delay.Label}.", hub.Id);
                continue;
            }
            foreach (var (b, qty) in due) b.Receive(qty);
            Emit(at, SimulationEventKind.SupplierReceipt, EventSeverity.Info, $"Supplier receipt at {hub.Code}: {due.Count} SKU{(due.Count == 1 ? "" : "s")}",
                $"{due.Sum(x => x.Qty):N0} units received under standing supplier contracts.", hub.Id);
        }
    }

    private void Returns(DateTimeOffset until)
    {
        foreach (var v in s.Vehicles.Values.Where(v => v.ReturnsAt is { } r && r <= until)) v.Arrive(v.HomeWarehouseId);
    }

    // Nightly hub → DC linehaul: replenish positions at or below their reorder point up to ROP + RegionalCoverDays,
    // counting stock already on the way, never taking the hub below its own safety stock, one truck per lane.
    private void Linehauls(DateTimeOffset from, DateTimeOffset until)
    {
        foreach (var at in DailyAt(SimulationEngine.LinehaulUtc, from, until))
        foreach (var hub in s.Warehouses.Values.Where(w => w.Kind == WarehouseKind.Hub).OrderBy(w => w.Code))
        {
            var committed = new Dictionary<Guid, int>(); // hub stock promised to earlier lanes tonight
            var reservedVehicles = s.Shipments.Where(x => x.Status is ShipmentStatus.Planned or ShipmentStatus.Loading).Select(x => x.VehicleId).ToHashSet();
            var inbound = s.Shipments.Where(x => SimulationEngine.Open.Contains(x.Status))
                .SelectMany(x => x.Lines.Select(l => (x.DestinationWarehouseId, l.ProductId, l.Quantity)))
                .GroupBy(x => (x.DestinationWarehouseId, x.ProductId)).ToDictionary(g => g.Key, g => g.Sum(x => x.Quantity));

            var routes = s.Lanes.Values
                .Select(l => (Lane: l, Dest: l.OriginWarehouseId == hub.Id ? l.DestinationWarehouseId : l.DestinationWarehouseId == hub.Id ? l.OriginWarehouseId : Guid.Empty))
                .Where(r => r.Dest != Guid.Empty && s.Warehouses.TryGetValue(r.Dest, out var d) && d.Kind == WarehouseKind.Regional)
                .OrderBy(r => Code(r.Dest));

            foreach (var (lane, dest) in routes)
            {
                var needs = s.Balances.Where(b => b.WarehouseId == dest)
                    .Select(b =>
                    {
                        var onWay = inbound.GetValueOrDefault((dest, b.ProductId));
                        var position = b.Available + onWay;
                        if (position > b.ReorderPoint) return (Balance: b, Qty: 0);
                        var orderUpTo = b.ReorderPoint + (int)Math.Ceiling(b.AverageDailyDemand * SimulationEngine.RegionalCoverDays);
                        var hubStock = byPosition.GetValueOrDefault((hub.Id, b.ProductId));
                        var spare = hubStock is null ? 0 : hubStock.Available - hubStock.SafetyStock - committed.GetValueOrDefault(b.ProductId);
                        return (Balance: b, Qty: Math.Min(orderUpTo - position, spare));
                    })
                    .Where(n => n.Qty > 0)
                    .OrderBy(n => n.Balance.DaysOfCover ?? decimal.MaxValue) // most urgent first
                    .ToList();
                if (needs.Count == 0) continue;

                if (LaneClosed(lane.Id, at))
                {
                    Emit(at, SimulationEventKind.LinehaulHeld, EventSeverity.Warning, $"Tonight's {hub.Code} → {Code(dest)} linehaul held — lane closed",
                        $"{needs.Count} SKU positions at {Code(dest)} wait for the lane to reopen.", dest);
                    continue;
                }

                var vehicle = s.Vehicles.Values
                    .Where(v => v.Status == VehicleStatus.Available && v.CurrentWarehouseId == hub.Id && !reservedVehicles.Contains(v.Id))
                    .OrderByDescending(v => v.CapacityM3).ThenBy(v => v.Registration).FirstOrDefault();
                if (vehicle is null)
                {
                    Emit(at, SimulationEventKind.NoVehicleAvailable, EventSeverity.Warning, $"No truck for tonight's {hub.Code} → {Code(dest)} linehaul",
                        $"{needs.Count} SKU positions at {Code(dest)} wait for the next departure.", dest);
                    continue;
                }
                var vehicleId = vehicle.Id;

                var shipment = new Shipment(s.WorkspaceId, NextNumber(), hub.Id, dest, lane.Id, vehicleId, at, at.AddHours((double)lane.TransitHours));
                var capacity = vehicle.CapacityM3;
                foreach (var (b, qty) in needs)
                {
                    var volume = s.Products.TryGetValue(b.ProductId, out var p) && p.UnitVolumeM3 > 0 ? p.UnitVolumeM3 : 0.001m;
                    var take = (int)Math.Min(qty, Math.Floor(capacity / volume));
                    if (take <= 0) continue;
                    shipment.AddLine(b.ProductId, take);
                    capacity -= take * volume;
                    committed[b.ProductId] = committed.GetValueOrDefault(b.ProductId) + take;
                }
                if (shipment.Lines.Count == 0) continue;
                s.Shipments.Add(shipment);
                CreatedShipments.Add(shipment);
                reservedVehicles.Add(vehicleId);
            }
        }
    }

    private void StockTransitions(Dictionary<Guid, StockStatus> before, DateTimeOffset at)
    {
        foreach (var b in s.Balances)
        {
            var was = before.GetValueOrDefault(b.Id, StockStatus.Healthy);
            var now = b.Status;
            if (now <= was) continue; // only report deterioration; recoveries are visible through deliveries
            var sku = s.Products.TryGetValue(b.ProductId, out var p) ? p.Sku : "SKU";
            var where = Code(b.WarehouseId);
            var cover = b.DaysOfCover is { } d ? $"{d:0.#} days of cover left" : "no demand";
            switch (now)
            {
                case StockStatus.Stockout:
                    Emit(at, SimulationEventKind.Stockout, EventSeverity.Critical, $"Stockout · {sku} at {where}",
                        "Customer demand is now going unserved (lost sales).", b.WarehouseId, productId: b.ProductId);
                    break;
                case StockStatus.Critical:
                    Emit(at, SimulationEventKind.StockCritical, EventSeverity.Warning, $"Below safety stock · {sku} at {where}",
                        $"{b.Available:N0} available ({cover}); safety stock is {b.SafetyStock:N0}.", b.WarehouseId, productId: b.ProductId);
                    break;
                case StockStatus.Low:
                    Emit(at, SimulationEventKind.StockLow, EventSeverity.Info, $"Reorder point reached · {sku} at {where}",
                        $"{b.Available:N0} available ({cover}).", b.WarehouseId, productId: b.ProductId);
                    break;
            }
        }
    }
}
