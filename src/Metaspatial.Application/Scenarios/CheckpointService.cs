using Metaspatial.Application.Abstractions;
using Metaspatial.Application.Access;
using Metaspatial.Application.Simulation;
using Metaspatial.Contracts.Scenarios;
using Metaspatial.Contracts.Simulation;
using Metaspatial.Domain.Audit;
using Metaspatial.Domain.Common;
using Metaspatial.Domain.Simulation;
using Microsoft.EntityFrameworkCore;

namespace Metaspatial.Application.Scenarios;

/// <summary>Named snapshots of the live simulation: capture, restore (replay from), delete.</summary>
public sealed class CheckpointService(IAppDbContext db, ITenantContext tenant, SimulationLocks locks, SimulationBaselines baselines,
    ISimulationNotifier notifier, IAuditLog audit)
{
    public const int MaxCheckpoints = 40;

    public async Task<IReadOnlyList<CheckpointDto>> ListAsync(CancellationToken ct)
    {
        return await db.SimulationCheckpoints.AsNoTracking().OrderByDescending(c => c.CreatedAt)
            .Select(c => new CheckpointDto(c.Id, c.Name, c.Note, c.SimulationTime, c.Positions, c.OpenShipments, c.Disruptions, c.CreatedByName, c.CreatedAt))
            .ToListAsync(ct);
    }

    public async Task<CheckpointDto> CaptureAsync(CaptureCheckpointRequest request, CancellationToken ct)
    {
        await RequireSimulatedAsync(db, tenant, ct);
        var wsId = tenant.RequireWorkspace();
        if (await db.SimulationCheckpoints.CountAsync(ct) >= MaxCheckpoints)
            throw new DomainException($"This workspace already has {MaxCheckpoints} checkpoints. Delete one first.");
        var user = tenant.UserId ?? throw new ForbiddenException("A signed-in user is required.");

        using var _ = await locks.AcquireAsync(wsId, ct);
        var ws = await db.Workspaces.AsNoTracking().SingleAsync(w => w.Id == wsId, ct);
        var payload = await CheckpointPayload.CaptureAsync(db, ws.SimulationTime, ct);
        var cp = new SimulationCheckpoint(ws.Id, request.Name, request.Note, ws.SimulationTime, payload.Serialize(), payload.Balances.Count,
            payload.Shipments.Count, payload.Disruptions.Count, user, tenant.ActorName);
        db.SimulationCheckpoints.Add(cp);
        audit.Record("checkpoint.capture", "Checkpoint", cp.Id.ToString(), AuditOutcome.Success, after: new { cp.Name, cp.SimulationTime });
        await db.SaveChangesAsync(ct);
        return ToDto(cp);
    }

    /// <summary>Puts the live simulation back to the checkpoint (paused), so it can be replayed from there.</summary>
    public async Task<SimulationStateDto> RestoreAsync(Guid id, CancellationToken ct)
    {
        var wsId = tenant.RequireWorkspace();
        using var _ = await locks.AcquireAsync(wsId, ct);
        var cp = await db.SimulationCheckpoints.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct) ?? throw new NotFoundException("Checkpoint not found.");
        var ws = await db.Workspaces.SingleAsync(w => w.Id == wsId, ct);
        var baseline = await baselines.EnsureAsync(ws, ct);
        var before = ws.SimulationTime;

        await CheckpointPayload.Deserialize(cp.Payload).RestoreAsync(db, ws.Id, ct);
        ws.ResetClock(cp.SimulationTime);
        var e = new SimulationEvent(ws.Id, cp.SimulationTime, SimulationEventKind.CheckpointRestored, EventSeverity.Info,
            $"Checkpoint restored · {cp.Name}", $"Restored by {tenant.ActorName}; the clock is paused here.");
        db.SimulationEvents.Add(e);
        audit.Record("checkpoint.restore", "Checkpoint", cp.Id.ToString(), AuditOutcome.Success, before: new { SimulationTime = before },
            after: new { cp.Name, cp.SimulationTime });
        await db.SaveChangesAsync(ct);

        var state = SimulationService.ToState(ws, baseline.SimulationTime);
        await notifier.PublishAsync(ws.Id, new SimulationTickDto(state, [SimulationService.ToDto(e)]), ct);
        return state;
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct)
    {
        var cp = await db.SimulationCheckpoints.FirstOrDefaultAsync(c => c.Id == id, ct) ?? throw new NotFoundException("Checkpoint not found.");
        db.SimulationCheckpoints.Remove(cp);
        audit.Record("checkpoint.delete", "Checkpoint", cp.Id.ToString(), AuditOutcome.Success, before: new { cp.Name, cp.SimulationTime });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Checkpoints, live disruptions and injected scenarios change the network's state; a live workspace's state is its real records.</summary>
    public static async Task RequireSimulatedAsync(IAppDbContext db, ITenantContext tenant, CancellationToken ct)
    {
        var wsId = tenant.RequireWorkspace();
        if (await db.Workspaces.AnyAsync(w => w.Id == wsId && w.Mode == Domain.Tenancy.WorkspaceMode.Live, ct))
            throw new DomainException("This is a live workspace: disruptions, checkpoints and injected scenarios would change real records, so they are only available in the simulated demo. Use a Scenario Studio what-if to forecast their effect instead.");
    }

    private static CheckpointDto ToDto(SimulationCheckpoint c) =>
        new(c.Id, c.Name, c.Note, c.SimulationTime, c.Positions, c.OpenShipments, c.Disruptions, c.CreatedByName, c.CreatedAt);
}
