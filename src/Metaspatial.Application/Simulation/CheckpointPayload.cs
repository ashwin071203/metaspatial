using System.Text.Json;
using System.Text.Json.Serialization;
using Metaspatial.Application.Abstractions;
using Metaspatial.Domain.Inventory;
using Metaspatial.Domain.Logistics;
using Metaspatial.Domain.Procurement;
using Metaspatial.Domain.Simulation;
using Microsoft.EntityFrameworkCore;

namespace Metaspatial.Application.Simulation;

/// <summary>
/// Self-contained operational state at one simulation instant: every stock position (with its policy), the fleet, open
/// shipments and supplier orders in full, the ids of everything that existed (so later creations can be told apart), and the
/// live disruptions. Enough to rebuild a detached branch, or to put the live simulation back exactly where it was.
/// </summary>
public sealed record CheckpointPayload(DateTimeOffset Time, List<CheckpointPayload.BalanceSnap> Balances, List<CheckpointPayload.VehicleSnap> Vehicles,
    List<CheckpointPayload.ShipmentSnap> Shipments, List<Guid> ShipmentIds, List<CheckpointPayload.OrderSnap> Orders, List<Guid> OrderIds,
    List<CheckpointPayload.DisruptionSnap> Disruptions)
{
    public static readonly JsonSerializerOptions Json = new() { Converters = { new JsonStringEnumConverter() } };

    public sealed record BalanceSnap(Guid Id, Guid WarehouseId, Guid ProductId, int OnHand, int Reserved, int SafetyStock, int ReorderPoint,
        decimal AverageDailyDemand, int LostDemandUnits)
    {
        public InventoryBalance ToEntity(Guid ws) =>
            InventoryBalance.FromSnapshot(Id, ws, WarehouseId, ProductId, OnHand, Reserved, SafetyStock, ReorderPoint, AverageDailyDemand, LostDemandUnits);
    }

    public sealed record VehicleSnap(Guid Id, VehicleStatus Status, Guid? CurrentWarehouseId, DateTimeOffset? ReturnsAt);

    public sealed record ShipmentSnap(Guid Id, string Number, Guid Origin, Guid Destination, Guid LaneId, Guid VehicleId, DateTimeOffset PlannedDeparture,
        ShipmentStatus Status, DateTimeOffset? DepartedAt, DateTimeOffset Eta, List<LineSnap> Lines)
    {
        public IReadOnlyList<(Guid, int)> LineTuples => Lines.Select(l => (l.ProductId, l.Quantity)).ToList();
        public Shipment ToEntity(Guid ws) =>
            Shipment.FromSnapshot(Id, ws, Number, Origin, Destination, LaneId, VehicleId, PlannedDeparture, Status, DepartedAt, Eta, null, LineTuples);
    }

    public sealed record LineSnap(Guid ProductId, int Quantity);

    public sealed record OrderSnap(Guid Id, string Number, Guid WarehouseId, Guid ProductId, int Units, decimal TotalCost, DateTimeOffset OrderedAt,
        DateTimeOffset ExpectedArrival, Guid? ProposalId, Guid? SupplierId = null, Guid? RfqId = null, decimal? UnitPrice = null, decimal? GoodsCost = null,
        decimal FreightCost = 0, DateTimeOffset? PromisedArrival = null)
    {
        public SupplierOrder ToEntity(Guid ws) =>
            SupplierOrder.FromSnapshot(Id, ws, Number, WarehouseId, ProductId, Units, TotalCost, OrderedAt, ExpectedArrival, ProposalId, SupplierId, RfqId,
                UnitPrice, GoodsCost, FreightCost, PromisedArrival);
    }

    public sealed record DisruptionSnap(Guid Id, DisruptionKind Kind, Guid? LaneId, Guid? WarehouseId, string? Category, decimal Percent,
        DateTimeOffset StartsAt, DateTimeOffset EndsAt, string Label, string? Note, Guid CreatedByUserId, string CreatedByName, Guid? ScenarioId)
    {
        public DisruptionWindow ToWindow() => new(Id, Kind, StartsAt, EndsAt, LaneId, WarehouseId, Category, Percent, Label);
    }

    public string Serialize() => JsonSerializer.Serialize(this, Json);

    public static CheckpointPayload Deserialize(string json) =>
        JsonSerializer.Deserialize<CheckpointPayload>(json, Json) ?? throw new InvalidOperationException("Checkpoint payload is unreadable.");

    /// <summary>Captures the current workspace's live state (the tenant filter scopes every query).</summary>
    public static async Task<CheckpointPayload> CaptureAsync(IAppDbContext db, DateTimeOffset time, CancellationToken ct)
    {
        var balances = await db.InventoryBalances.AsNoTracking()
            .Select(b => new BalanceSnap(b.Id, b.WarehouseId, b.ProductId, b.OnHand, b.Reserved, b.SafetyStock, b.ReorderPoint, b.AverageDailyDemand, b.LostDemandUnits))
            .ToListAsync(ct);
        var vehicles = await db.Vehicles.AsNoTracking().Select(v => new VehicleSnap(v.Id, v.Status, v.CurrentWarehouseId, v.ReturnsAt)).ToListAsync(ct);
        var open = await db.Shipments.AsNoTracking().Include(s => s.Lines).Where(s => SimulationEngine.Open.Contains(s.Status)).ToListAsync(ct);
        var shipmentIds = await db.Shipments.AsNoTracking().Select(s => s.Id).ToListAsync(ct);
        var orders = await db.SupplierOrders.AsNoTracking().Where(o => o.Status == SupplierOrderStatus.Open)
            .Select(o => new OrderSnap(o.Id, o.Number, o.WarehouseId, o.ProductId, o.Units, o.TotalCost, o.OrderedAt, o.ExpectedArrival, o.ProposalId,
                o.SupplierId, o.RfqId, o.UnitPrice, o.GoodsCost, o.FreightCost, o.PromisedArrival))
            .ToListAsync(ct);
        var orderIds = await db.SupplierOrders.AsNoTracking().Select(o => o.Id).ToListAsync(ct);
        var disruptions = await db.Disruptions.AsNoTracking().Where(d => d.EndsAt >= time).ToListAsync(ct);

        return new CheckpointPayload(time,
            balances.OrderBy(b => b.Id).ToList(),
            vehicles.OrderBy(v => v.Id).ToList(),
            open.OrderBy(s => s.Id).Select(s => new ShipmentSnap(s.Id, s.Number, s.OriginWarehouseId, s.DestinationWarehouseId, s.LaneId, s.VehicleId,
                s.PlannedDeparture, s.Status, s.DepartedAt, s.Eta, s.Lines.OrderBy(l => l.ProductId).Select(l => new LineSnap(l.ProductId, l.Quantity)).ToList())).ToList(),
            shipmentIds,
            orders.OrderBy(o => o.Id).ToList(),
            orderIds,
            disruptions.OrderBy(d => d.StartsAt).ThenBy(d => d.Id).Select(d => new DisruptionSnap(d.Id, d.Kind, d.LaneId, d.WarehouseId, d.Category, d.Percent,
                d.StartsAt, d.EndsAt, d.Label, d.Note, d.CreatedByUserId, d.CreatedByName, d.ScenarioId)).ToList());
    }

    /// <summary>
    /// Puts the live workspace back to this state on tracked entities: stock, fleet and open work are restored, anything created
    /// after the checkpoint is removed, events after it are deleted and its disruptions replace the live ones.
    /// The caller resets the clock and saves the unit of work.
    /// </summary>
    public async Task RestoreAsync(IAppDbContext db, Guid workspaceId, CancellationToken ct)
    {
        var balanceSnaps = Balances.ToDictionary(b => b.Id);
        var existingBalances = await db.InventoryBalances.ToListAsync(ct);
        foreach (var b in existingBalances)
        {
            if (balanceSnaps.TryGetValue(b.Id, out var s)) b.Restore(s.OnHand, s.Reserved, s.LostDemandUnits);
            else db.InventoryBalances.Remove(b);
        }
        var present = existingBalances.Select(b => b.Id).ToHashSet();
        db.InventoryBalances.AddRange(Balances.Where(b => !present.Contains(b.Id)).Select(b => b.ToEntity(workspaceId)));

        var vehicleSnaps = Vehicles.ToDictionary(v => v.Id);
        foreach (var v in await db.Vehicles.ToListAsync(ct))
            if (vehicleSnaps.TryGetValue(v.Id, out var s)) v.Restore(s.Status, s.CurrentWarehouseId, s.ReturnsAt);

        var openSnaps = Shipments.ToDictionary(s => s.Id);
        var known = ShipmentIds.ToHashSet();
        var existingShipments = await db.Shipments.Include(s => s.Lines).ToListAsync(ct);
        foreach (var sh in existingShipments)
        {
            if (openSnaps.TryGetValue(sh.Id, out var s)) sh.Restore(s.Status, s.DepartedAt, s.Eta, null, s.LineTuples);
            else if (!known.Contains(sh.Id)) db.Shipments.Remove(sh); // created after the checkpoint
        }
        var presentShipments = existingShipments.Select(s => s.Id).ToHashSet();
        db.Shipments.AddRange(Shipments.Where(s => !presentShipments.Contains(s.Id)).Select(s => s.ToEntity(workspaceId)));

        var openOrders = Orders.ToDictionary(o => o.Id);
        var knownOrders = OrderIds.ToHashSet();
        var existingOrders = await db.SupplierOrders.ToListAsync(ct);
        foreach (var o in existingOrders)
        {
            if (openOrders.ContainsKey(o.Id)) o.Reopen();
            else if (!knownOrders.Contains(o.Id)) db.SupplierOrders.Remove(o);
        }
        var presentOrders = existingOrders.Select(o => o.Id).ToHashSet();
        db.SupplierOrders.AddRange(Orders.Where(o => !presentOrders.Contains(o.Id)).Select(o => o.ToEntity(workspaceId)));

        // RFQs belong to the timeline too: later ones go, and awards made later are undone (their purchase orders were removed above).
        await db.Rfqs.Where(r => r.IssuedAt > Time).ExecuteDeleteAsync(ct);
        foreach (var r in await db.Rfqs.Where(r => r.AwardedAt > Time).ToListAsync(ct)) r.RevertAward();
        await db.SimulationEvents.Where(e => e.OccurredAt > Time).ExecuteDeleteAsync(ct);
        await db.Disruptions.ExecuteDeleteAsync(ct);
        db.Disruptions.AddRange(Disruptions.Where(d => d.EndsAt > d.StartsAt).Select(d => new Disruption(workspaceId, d.Kind, d.LaneId, d.WarehouseId, d.Category, d.Percent, d.StartsAt,
            d.EndsAt, d.Label, d.Note, d.CreatedByUserId, d.CreatedByName, d.ScenarioId)));
    }
}
