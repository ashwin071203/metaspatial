using System.Text.Json;
using System.Text.Json.Serialization;
using Metaspatial.Application.Abstractions;
using Metaspatial.Domain.Logistics;
using Metaspatial.Domain.Simulation;
using Metaspatial.Domain.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace Metaspatial.Application.Simulation;

/// <summary>
/// Captures and restores the mutable operational state of a workspace (stock, fleet, shipments and the clock),
/// so a simulation can be replayed from the same starting point. Master data (products, sites, lanes) is not touched.
/// Queries are scoped explicitly by workspace id because this also runs during seeding, outside any request.
/// </summary>
public sealed class SimulationBaselines(IAppDbContext db)
{
    private static readonly JsonSerializerOptions Json = new() { Converters = { new JsonStringEnumConverter() } };

    private sealed record Payload(List<BalanceState> Balances, List<VehicleState> Vehicles, List<ShipmentState> Shipments);
    private sealed record BalanceState(Guid Id, int OnHand, int Reserved, int LostDemandUnits);
    private sealed record VehicleState(Guid Id, VehicleStatus Status, Guid? CurrentWarehouseId, DateTimeOffset? ReturnsAt);
    private sealed record ShipmentState(Guid Id, ShipmentStatus Status, DateTimeOffset? DepartedAt, DateTimeOffset Eta,
        DateTimeOffset? DeliveredAt, List<LineState> Lines);
    private sealed record LineState(Guid ProductId, int Quantity);

    public Task<SimulationBaseline?> FindAsync(Guid workspaceId, CancellationToken ct) =>
        db.SimulationBaselines.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(b => b.WorkspaceId == workspaceId, ct);

    /// <summary>Returns the workspace's baseline, capturing the current state as the baseline if none exists yet.</summary>
    public async Task<SimulationBaseline> EnsureAsync(Workspace ws, CancellationToken ct) =>
        await FindAsync(ws.Id, ct) ?? await CaptureAsync(ws, ct);

    public async Task<SimulationBaseline> CaptureAsync(Workspace ws, CancellationToken ct)
    {
        var balances = await db.InventoryBalances.IgnoreQueryFilters().AsNoTracking().Where(b => b.WorkspaceId == ws.Id)
            .Select(b => new BalanceState(b.Id, b.OnHand, b.Reserved, b.LostDemandUnits)).ToListAsync(ct);
        var vehicles = await db.Vehicles.IgnoreQueryFilters().AsNoTracking().Where(v => v.WorkspaceId == ws.Id)
            .Select(v => new VehicleState(v.Id, v.Status, v.CurrentWarehouseId, v.ReturnsAt)).ToListAsync(ct);
        var shipments = (await db.Shipments.IgnoreQueryFilters().AsNoTracking().Include(s => s.Lines).Where(s => s.WorkspaceId == ws.Id).ToListAsync(ct))
            .Select(s => new ShipmentState(s.Id, s.Status, s.DepartedAt, s.Eta, s.DeliveredAt,
                s.Lines.Select(l => new LineState(l.ProductId, l.Quantity)).ToList()))
            .ToList();

        var baseline = new SimulationBaseline(ws.Id, ws.SimulationTime, JsonSerializer.Serialize(new Payload(balances, vehicles, shipments), Json));
        db.SimulationBaselines.Add(baseline);
        await db.SaveChangesAsync(ct);
        return baseline;
    }

    /// <summary>Restores the baseline onto tracked entities and pauses the clock. The caller saves the unit of work.</summary>
    public async Task RestoreAsync(Workspace ws, SimulationBaseline baseline, CancellationToken ct)
    {
        var payload = JsonSerializer.Deserialize<Payload>(baseline.Payload, Json)
                      ?? throw new InvalidOperationException("Simulation baseline is unreadable.");

        var balanceStates = payload.Balances.ToDictionary(b => b.Id);
        foreach (var b in await db.InventoryBalances.IgnoreQueryFilters().Where(b => b.WorkspaceId == ws.Id).ToListAsync(ct))
        {
            if (balanceStates.TryGetValue(b.Id, out var s)) b.Restore(s.OnHand, s.Reserved, s.LostDemandUnits);
            else db.InventoryBalances.Remove(b); // stocking position created during the run
        }

        var vehicleStates = payload.Vehicles.ToDictionary(v => v.Id);
        foreach (var v in await db.Vehicles.IgnoreQueryFilters().Where(v => v.WorkspaceId == ws.Id).ToListAsync(ct))
            if (vehicleStates.TryGetValue(v.Id, out var s)) v.Restore(s.Status, s.CurrentWarehouseId, s.ReturnsAt);

        var shipmentStates = payload.Shipments.ToDictionary(s => s.Id);
        foreach (var sh in await db.Shipments.IgnoreQueryFilters().Include(s => s.Lines).Where(s => s.WorkspaceId == ws.Id).ToListAsync(ct))
        {
            if (shipmentStates.TryGetValue(sh.Id, out var s))
                sh.Restore(s.Status, s.DepartedAt, s.Eta, s.DeliveredAt, s.Lines.Select(l => (l.ProductId, l.Quantity)).ToList());
            else db.Shipments.Remove(sh); // created during the run
        }

        // Orders placed during the run go (proposal spot buys and RFQ awards), and so do RFQs issued during it. Supplier history from
        // before the simulation started is kept: it is what the scorecards are built on.
        await db.SupplierOrders.IgnoreQueryFilters().Where(o => o.WorkspaceId == ws.Id && o.OrderedAt >= baseline.SimulationTime).ExecuteDeleteAsync(ct);
        await db.Rfqs.IgnoreQueryFilters().Where(r => r.WorkspaceId == ws.Id && r.IssuedAt >= baseline.SimulationTime).ExecuteDeleteAsync(ct);
        await db.SimulationEvents.IgnoreQueryFilters().Where(e => e.WorkspaceId == ws.Id).ExecuteDeleteAsync(ct);
        await db.Disruptions.IgnoreQueryFilters().Where(d => d.WorkspaceId == ws.Id).ExecuteDeleteAsync(ct);
        ws.ResetClock(baseline.SimulationTime);
    }
}
