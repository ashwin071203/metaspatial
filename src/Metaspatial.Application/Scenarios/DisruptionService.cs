using Metaspatial.Application.Abstractions;
using Metaspatial.Application.Access;
using Metaspatial.Application.Simulation;
using Metaspatial.Contracts.Scenarios;
using Metaspatial.Contracts.Simulation;
using Metaspatial.Domain.Access;
using Metaspatial.Domain.Audit;
using Metaspatial.Domain.Common;
using Metaspatial.Domain.Inventory;
using Metaspatial.Domain.Network;
using Metaspatial.Domain.Simulation;
using Microsoft.EntityFrameworkCore;

namespace Metaspatial.Application.Scenarios;

/// <summary>Turns relative disruption specs into absolute windows, validating them against the network.</summary>
public static class DisruptionSpecs
{
    public const int MaxPerRequest = 8;

    public sealed record Resolved(DisruptionKind Kind, Guid? LaneId, Guid? WarehouseId, string? Category, decimal Percent,
        DateTimeOffset StartsAt, DateTimeOffset EndsAt, string Label)
    {
        public DisruptionWindow ToWindow(Guid id) => new(id, Kind, StartsAt, EndsAt, LaneId, WarehouseId, Category, Percent, Label);
    }

    public static List<Resolved> Resolve(IReadOnlyList<DisruptionSpecDto>? specs, DateTimeOffset start, IReadOnlyDictionary<Guid, Warehouse> warehouses,
        IReadOnlyDictionary<Guid, TransportLane> lanes, int? horizonDays, IReadOnlyCollection<string>? categories = null)
    {
        if (specs is null || specs.Count == 0) throw new DomainException("Add at least one disruption.");
        if (specs.Count > MaxPerRequest) throw new DomainException($"At most {MaxPerRequest} disruptions at a time.");
        return specs.Select((spec, i) =>
        {
            var n = specs.Count > 1 ? $"Disruption {i + 1}: " : "";
            if (!Enum.TryParse<DisruptionKind>(spec.Kind, true, out var kind) || !Enum.IsDefined(kind))
                throw new DomainException($"{n}kind must be LaneClosure, SupplierDelay or DemandSpike.");
            if (double.IsNaN(spec.StartHours) || spec.StartHours < 0) throw new DomainException($"{n}it cannot start in the past.");
            if (horizonDays is { } h && spec.StartHours >= h * 24) throw new DomainException($"{n}it must start within the {h}-day horizon.");
            if (double.IsNaN(spec.DurationHours) || spec.DurationHours < 1) throw new DomainException($"{n}it must last at least an hour.");
            if (spec.DurationHours > 30 * 24) throw new DomainException($"{n}it can last at most 30 days.");

            Guid? laneId = null, warehouseId = null;
            string? category = null;
            var percent = 0m;
            string label;
            string Code(Guid id) => warehouses.TryGetValue(id, out var w) ? w.Code : "?";
            switch (kind)
            {
                case DisruptionKind.LaneClosure:
                    if (spec.LaneId is not { } l || !lanes.TryGetValue(l, out var lane)) throw new DomainException($"{n}choose a lane to close.");
                    laneId = l;
                    label = $"Lane closure · {Code(lane.OriginWarehouseId)} ⇄ {Code(lane.DestinationWarehouseId)}";
                    break;
                case DisruptionKind.SupplierDelay:
                    if (spec.WarehouseId is { } hub)
                    {
                        if (!warehouses.TryGetValue(hub, out var w) || w.Kind != WarehouseKind.Hub)
                            throw new DomainException($"{n}supplier delays apply to a hub (standing receipts land there).");
                        warehouseId = hub;
                    }
                    label = $"Supplier delay{(warehouseId is { } x ? $" · {Code(x)}" : "")}";
                    break;
                default:
                    percent = Math.Round(spec.Percent ?? 0, 0);
                    if (percent is < 5 or > 300) throw new DomainException($"{n}a demand spike must be between +5% and +300%.");
                    if (spec.WarehouseId is { } site)
                    {
                        if (!warehouses.ContainsKey(site)) throw new DomainException($"{n}unknown site.");
                        warehouseId = site;
                    }
                    if (!string.IsNullOrWhiteSpace(spec.Category))
                    {
                        category = categories?.FirstOrDefault(x => x.Equals(spec.Category.Trim(), StringComparison.OrdinalIgnoreCase))
                            ?? throw new DomainException($"{n}unknown category.");
                    }
                    label = $"Demand +{percent:0}%{(category is { } cat ? $" · {cat}" : "")}{(warehouseId is { } ws ? $" · {Code(ws)}" : "")}";
                    break;
            }
            if (!string.IsNullOrWhiteSpace(spec.Label)) label = spec.Label.Trim();
            if (label.Length > Disruption.MaxLabelLength) label = label[..Disruption.MaxLabelLength];
            // Whole minutes keep windows aligned with how people read times.
            var startsAt = start.AddMinutes(Math.Round(spec.StartHours * 60));
            var endsAt = startsAt.AddMinutes(Math.Round(spec.DurationHours * 60));
            return new Resolved(kind, laneId, warehouseId, category, percent, startsAt, endsAt, label);
        }).ToList();
    }
}

/// <summary>Disruptions injected into the live simulation.</summary>
public sealed class DisruptionService(IAppDbContext db, ITenantContext tenant, SimulationLocks locks, SimulationBaselines baselines,
    ISimulationNotifier notifier, IAuditLog audit)
{
    public async Task<IReadOnlyList<LiveDisruptionDto>> ListAsync(CancellationToken ct)
    {
        var now = await db.Workspaces.Where(w => w.Id == tenant.RequireWorkspace()).Select(w => w.SimulationTime).SingleAsync(ct);
        var rows = await db.Disruptions.AsNoTracking().OrderByDescending(d => d.CreatedAt).Take(100).ToListAsync(ct);
        return rows.Select(d => ToDto(d, now)).ToList();
    }

    public async Task<IReadOnlyList<LiveDisruptionDto>> InjectAsync(InjectDisruptionsRequest request, Guid? scenarioId, CancellationToken ct)
    {
        await CheckpointService.RequireSimulatedAsync(db, tenant, ct);
        using var _ = await locks.AcquireAsync(tenant.RequireWorkspace(), ct);
        var ws = await db.Workspaces.SingleAsync(w => w.Id == tenant.RequireWorkspace(), ct);
        var warehouses = await db.Warehouses.AsNoTracking().ToDictionaryAsync(w => w.Id, ct);
        var lanes = await db.TransportLanes.AsNoTracking().ToDictionaryAsync(l => l.Id, ct);
        var categories = await db.Categories.Select(c => c.Name).ToListAsync(ct);
        var resolved = DisruptionSpecs.Resolve(request.Disruptions, ws.SimulationTime, warehouses, lanes, null, categories);
        var user = tenant.UserId ?? throw new ForbiddenException("A signed-in user is required.");
        await baselines.EnsureAsync(ws, ct); // so a reset can always take the network back to before the disruption

        var created = resolved.Select(r => new Disruption(ws.Id, r.Kind, r.LaneId, r.WarehouseId, r.Category, r.Percent, r.StartsAt, r.EndsAt, r.Label,
            request.Note, user, tenant.ActorName, scenarioId)).ToList();
        db.Disruptions.AddRange(created);
        audit.Record("disruption.inject", "Workspace", ws.Id.ToString(), AuditOutcome.Success,
            after: created.Select(d => new { d.Kind, d.Label, d.StartsAt, d.EndsAt, scenarioId }), detail: request.Note);
        await db.SaveChangesAsync(ct);
        await PublishAsync(ws, ct);
        return created.Select(d => ToDto(d, ws.SimulationTime)).ToList();
    }

    public async Task<LiveDisruptionDto> CancelAsync(Guid id, CancellationToken ct)
    {
        using var _ = await locks.AcquireAsync(tenant.RequireWorkspace(), ct);
        var ws = await db.Workspaces.SingleAsync(w => w.Id == tenant.RequireWorkspace(), ct);
        var d = await db.Disruptions.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Disruption not found.");
        d.Cancel(ws.SimulationTime);
        audit.Record("disruption.cancel", "Disruption", d.Id.ToString(), AuditOutcome.Success, after: new { d.Label, d.EndsAt });
        await db.SaveChangesAsync(ct);
        await PublishAsync(ws, ct);
        return ToDto(d, ws.SimulationTime);
    }

    private async Task PublishAsync(Domain.Tenancy.Workspace ws, CancellationToken ct)
    {
        var baseline = await baselines.FindAsync(ws.Id, ct);
        await notifier.PublishAsync(ws.Id, new SimulationTickDto(SimulationService.ToState(ws, baseline?.SimulationTime), []), ct);
    }

    private LiveDisruptionDto ToDto(Disruption d, DateTimeOffset now)
    {
        var status = d.CancelledAt is not null && d.EndsAt <= d.StartsAt ? "Cancelled"
            : d.EndsAt <= now ? (d.CancelledAt is not null ? "Cancelled" : "Ended")
            : d.StartsAt <= now ? "Active"
            : "Scheduled";
        return new LiveDisruptionDto(d.Id, d.Kind.ToString(), d.Label, d.LaneId, d.WarehouseId, d.Category?.ToString(), d.Percent, d.StartsAt, d.EndsAt,
            status, d.Note, d.CreatedByName, d.CreatedAt, d.ScenarioId,
            status is "Active" or "Scheduled" && tenant.HasPermission(Permissions.SimulationRun));
    }
}
