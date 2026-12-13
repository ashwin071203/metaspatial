using System.Collections.Concurrent;
using Metaspatial.Application.Abstractions;
using Metaspatial.Application.Access;
using Metaspatial.Contracts.Simulation;
using Metaspatial.Domain.Audit;
using Metaspatial.Domain.Common;
using Metaspatial.Domain.Simulation;
using Metaspatial.Domain.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace Metaspatial.Application.Simulation;

/// <summary>Pushes simulation updates to connected clients (SignalR in the API; a no-op elsewhere).</summary>
public interface ISimulationNotifier
{
    Task PublishAsync(Guid workspaceId, SimulationTickDto tick, CancellationToken ct);
}

/// <summary>
/// Serialises every change to a workspace's simulation (background ticks and user controls) within this process.
/// The workspace row's concurrency token protects against a second process doing the same.
/// </summary>
public sealed class SimulationLocks
{
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> locks = new();

    public async Task<IDisposable> AcquireAsync(Guid workspaceId, CancellationToken ct)
    {
        var gate = locks.GetOrAdd(workspaceId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        return new Releaser(gate);
    }

    private sealed class Releaser(SemaphoreSlim gate) : IDisposable
    {
        private int released;
        public void Dispose() { if (Interlocked.Exchange(ref released, 1) == 0) gate.Release(); }
    }
}

public sealed class SimulationService(IAppDbContext db, ITenantContext tenant, SimulationEngine engine, SimulationBaselines baselines,
    SimulationLocks locks, ISimulationNotifier notifier, IAuditLog audit)
{
    public const int MaxEventPage = 200;

    public async Task<SimulationStateDto> GetStateAsync(CancellationToken ct)
    {
        var ws = await LoadAsync(tracked: false, ct);
        var baseline = await baselines.FindAsync(ws.Id, ct);
        return ToState(ws, baseline?.SimulationTime);
    }

    public async Task<IReadOnlyList<SimulationEventDto>> GetEventsAsync(int? limit, string? severity, CancellationToken ct)
    {
        var take = Math.Clamp(limit ?? 50, 1, MaxEventPage);
        var q = db.SimulationEvents.AsNoTracking();
        if (Enum.TryParse<EventSeverity>(severity, true, out var sev)) q = q.Where(e => e.Severity == sev);
        var rows = await q.OrderByDescending(e => e.OccurredAt).ThenByDescending(e => e.Id).Take(take).ToListAsync(ct);
        return rows.Select(ToDto).ToList();
    }

    public async Task<SimulationStateDto> ControlAsync(SimulationControlRequest request, CancellationToken ct)
    {
        var action = request.Action?.Trim().ToLowerInvariant() ?? "";
        using var _ = await locks.AcquireAsync(tenant.RequireWorkspace(), ct);
        var ws = await LoadAsync(tracked: true, ct);
        var baseline = await baselines.EnsureAsync(ws, ct);
        var before = new { ws.SimulationTime, ws.SimulationRunning, ws.SimulationSpeed };
        IReadOnlyList<SimulationEvent> events = [];

        switch (action)
        {
            case "play":
                ws.StartSimulation(request.Speed);
                break;
            case "pause":
                ws.PauseSimulation();
                break;
            case "speed":
                ws.SetSimulationSpeed(request.Speed ?? throw new DomainException("Speed is required."));
                break;
            case "step":
                if (ws.SimulationRunning) throw new ConflictException("Pause the simulation before stepping.");
                var minutes = request.StepMinutes ?? 60;
                if (minutes is < 1 or > 1440) throw new DomainException("A step must be between 1 minute and 24 hours.");
                events = await engine.AdvanceAsync(ws, ws.SimulationTime.AddMinutes(minutes), ct);
                break;
            case "reset":
                await baselines.RestoreAsync(ws, baseline, ct);
                var reset = new SimulationEvent(ws.Id, baseline.SimulationTime, SimulationEventKind.ClockReset, EventSeverity.Info,
                    "Simulation reset to baseline", $"Reset by {tenant.ActorName}.");
                db.SimulationEvents.Add(reset);
                events = [reset];
                break;
            default:
                throw new DomainException("Action must be one of: play, pause, speed, step, reset.");
        }

        audit.Record($"simulation.{action}", "Workspace", ws.Id.ToString(), AuditOutcome.Success, before,
            new { ws.SimulationTime, ws.SimulationRunning, ws.SimulationSpeed });
        await db.SaveChangesAsync(ct);

        var state = ToState(ws, baseline.SimulationTime);
        await notifier.PublishAsync(ws.Id, new SimulationTickDto(state, events.Select(ToDto).ToList()), ct);
        return state;
    }

    /// <summary>Background tick: advances a running workspace by elapsed real time × speed. Requires a system tenant context.</summary>
    public async Task TickAsync(TimeSpan realElapsed, CancellationToken ct)
    {
        using var _ = await locks.AcquireAsync(tenant.RequireWorkspace(), ct);
        var ws = await LoadAsync(tracked: true, ct);
        if (!ws.SimulationRunning) return;
        var to = ws.SimulationTime + TimeSpan.FromSeconds(Math.Round(realElapsed.TotalSeconds * ws.SimulationSpeed));
        var events = await engine.AdvanceAsync(ws, to, ct);
        var baseline = await baselines.FindAsync(ws.Id, ct);
        await notifier.PublishAsync(ws.Id, new SimulationTickDto(ToState(ws, baseline?.SimulationTime), events.Select(ToDto).ToList()), ct);
    }

    /// <summary>Pauses a running workspace on the platform's behalf (e.g. nobody is watching). Requires a system tenant context.</summary>
    public async Task AutoPauseAsync(string reason, CancellationToken ct)
    {
        using var _ = await locks.AcquireAsync(tenant.RequireWorkspace(), ct);
        var ws = await LoadAsync(tracked: true, ct);
        if (!ws.SimulationRunning) return;
        ws.PauseSimulation();
        var e = new SimulationEvent(ws.Id, ws.SimulationTime, SimulationEventKind.AutoPaused, EventSeverity.Info, "Simulation paused automatically", reason);
        db.SimulationEvents.Add(e);
        audit.Record("simulation.autopause", "Workspace", ws.Id.ToString(), AuditOutcome.Success, detail: reason);
        await db.SaveChangesAsync(ct);
        var baseline = await baselines.FindAsync(ws.Id, ct);
        await notifier.PublishAsync(ws.Id, new SimulationTickDto(ToState(ws, baseline?.SimulationTime), [ToDto(e)]), ct);
    }

    private async Task<Workspace> LoadAsync(bool tracked, CancellationToken ct)
    {
        var id = tenant.RequireWorkspace();
        var q = tracked ? db.Workspaces : db.Workspaces.AsNoTracking();
        return await q.SingleOrDefaultAsync(w => w.Id == id, ct) ?? throw new NotFoundException("Workspace not found.");
    }

    public static SimulationStateDto ToState(Workspace ws, DateTimeOffset? baselineTime) =>
        new(ws.Now(DateTimeOffset.UtcNow), ws.SimulationRunning, ws.SimulationSpeed, Workspace.AllowedSpeeds, baselineTime, ws.IsLive);

    public static SimulationEventDto ToDto(SimulationEvent e) =>
        new(e.Id, e.OccurredAt, e.Kind.ToString(), e.Severity.ToString(), e.Title, e.Detail, e.WarehouseId, e.ShipmentId, e.ProductId);
}
