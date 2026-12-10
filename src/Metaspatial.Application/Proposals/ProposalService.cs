using System.Text.Json;
using Metaspatial.Application.Abstractions;
using Metaspatial.Application.Access;
using Metaspatial.Application.Directives;
using Metaspatial.Application.Simulation;
using Metaspatial.Contracts.Directives;
using Metaspatial.Contracts.Proposals;
using Metaspatial.Contracts.Simulation;
using Metaspatial.Domain.Access;
using Metaspatial.Domain.Audit;
using Metaspatial.Domain.Common;
using Metaspatial.Domain.Directives;
using Metaspatial.Domain.Proposals;
using Metaspatial.Domain.Simulation;
using Microsoft.EntityFrameworkCore;

namespace Metaspatial.Application.Proposals;

/// <summary>Pushes proposal changes to connected clients (SignalR in the API).</summary>
public interface IProposalNotifier
{
    Task PublishAsync(Guid workspaceId, ProposalSummaryDto proposal, CancellationToken ct);
}

public sealed class ProposalService(IAppDbContext db, ITenantContext tenant, ProposalExecutor executor, SimulationLocks locks,
    ISimulationNotifier simulation, IProposalNotifier notifier, SimulationBaselines baselines, IAuditLog audit,
    TimeProvider time)
{
    private static JsonSerializerOptions Json => DirectiveService.Json;

    public async Task<ProposalDetailDto> CreateAsync(Guid directiveId, CreateProposalRequest request, CancellationToken ct)
    {
        var directive = await db.Directives.AsNoTracking().SingleOrDefaultAsync(d => d.Id == directiveId, ct)
                        ?? throw new NotFoundException("Directive not found.");
        if (directive.Status != DirectiveStatus.Completed || directive.PlanJson is null)
            throw new DomainException($"{directive.Number} has no completed plan to propose from.");
        var plan = JsonSerializer.Deserialize<PlanDto>(directive.PlanJson, Json)!;
        var option = plan.Options.SingleOrDefault(o => o.Key == request.OptionKey)
                     ?? throw new DomainException($"{directive.Number}'s plan has no option '{request.OptionKey}'.");
        if (option.Moves.Count == 0 && option.Purchases.Count == 0)
            throw new DomainException("This option changes nothing, so there is nothing to approve.");

        var duplicate = await db.Proposals.AsNoTracking()
            .Where(p => p.DirectiveId == directiveId && p.OptionKey == option.Key && p.Status == ProposalStatus.Pending)
            .Select(p => p.Number).FirstOrDefaultAsync(ct);
        if (duplicate is not null) throw new ConflictException($"This option is already awaiting a decision as {duplicate}.");

        var count = await db.Proposals.CountAsync(ct);
        var proposal = new Proposal(tenant.RequireWorkspace(), $"PRP-{count + 1:0000}", directive.Id, directive.Number, option.Key, option.Title,
            option.Description, plan.Headline, JsonSerializer.Serialize(option, Json), JsonSerializer.Serialize(plan.Options, Json), option.TotalCost,
            option.NetBenefit, request.Note, RequireUser(), tenant.ActorName, directive.SimulationTime);
        db.Proposals.Add(proposal);
        audit.Record("proposal.create", "Proposal", proposal.Id.ToString(), AuditOutcome.Success,
            after: new { proposal.Number, directive = directive.Number, proposal.OptionKey, proposal.TotalCost });
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException ex) when (ex is not DbUpdateConcurrencyException)
        {
            throw new ConflictException("Another proposal was created at the same moment. Please try again.");
        }
        await notifier.PublishAsync(proposal.WorkspaceId, ToSummary(proposal), ct);
        return await DetailAsync(proposal, ct);
    }

    /// <summary>Puts a plan from a completed optimisation run forward for approval. The same rules apply as for directive plans.</summary>
    public async Task<ProposalDetailDto> CreateFromOptimizationAsync(Guid runId, CreateProposalRequest request, CancellationToken ct)
    {
        var run = await db.OptimizationRuns.AsNoTracking().SingleOrDefaultAsync(r => r.Id == runId, ct)
                  ?? throw new NotFoundException("Optimisation run not found.");
        if (run.Status != Domain.Intelligence.RunStatus.Completed || run.PlansJson is null)
            throw new DomainException($"{run.Number} has no plan that can be proposed.");
        var plans = JsonSerializer.Deserialize<List<PlanOptionDto>>(run.PlansJson, Json)!;
        var option = plans.SingleOrDefault(o => o.Key == request.OptionKey)
                     ?? throw new DomainException($"{run.Number} has no plan '{request.OptionKey}'.");
        if (option.Moves.Count == 0 && option.Purchases.Count == 0)
            throw new DomainException("This plan changes nothing, so there is nothing to approve.");

        var duplicate = await db.Proposals.AsNoTracking()
            .Where(p => p.OptimizationRunId == runId && p.OptionKey == option.Key && p.Status == ProposalStatus.Pending)
            .Select(p => p.Number).FirstOrDefaultAsync(ct);
        if (duplicate is not null) throw new ConflictException($"This plan is already awaiting a decision as {duplicate}.");

        var count = await db.Proposals.CountAsync(ct);
        var headline = $"{run.Kind} optimisation {run.Number}: solver status {run.SolverStatus}" +
                       (run.ProvenOptimal ? ", proven optimal." : $", not proven optimal (gap {run.Gap ?? 0:P1}).");
        var proposal = Proposal.FromOptimization(tenant.RequireWorkspace(), $"PRP-{count + 1:0000}", run.Id, run.Number, option.Key,
            option.Title.Length > 120 ? option.Title[..120] : option.Title, option.Description, headline,
            JsonSerializer.Serialize(option, Json), JsonSerializer.Serialize(plans, Json), option.TotalCost, option.NetBenefit, request.Note,
            RequireUser(), tenant.ActorName, run.CompletedAt ?? run.CreatedAt);
        db.Proposals.Add(proposal);
        audit.Record("proposal.create", "Proposal", proposal.Id.ToString(), AuditOutcome.Success,
            after: new { proposal.Number, optimization = run.Number, proposal.OptionKey, proposal.TotalCost, run.InputFingerprint });
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException ex) when (ex is not DbUpdateConcurrencyException)
        {
            throw new ConflictException("Another proposal was created at the same moment. Please try again.");
        }
        await notifier.PublishAsync(proposal.WorkspaceId, ToSummary(proposal), ct);
        return await DetailAsync(proposal, ct);
    }

    public async Task<IReadOnlyList<ProposalSummaryDto>> ListAsync(string? status, Guid? directiveId, CancellationToken ct)
    {
        var q = db.Proposals.AsNoTracking().Include(p => p.Decisions).AsQueryable();
        if (Enum.TryParse<ProposalStatus>(status, true, out var s)) q = q.Where(p => p.Status == s);
        if (directiveId is { } d) q = q.Where(p => p.DirectiveId == d);
        var rows = await q.OrderByDescending(p => p.ProposedAt).Take(100).ToListAsync(ct);
        return rows.Select(ToSummary).ToList();
    }

    public async Task<ProposalDetailDto> GetAsync(Guid id, CancellationToken ct) => await DetailAsync(await LoadAsync(id, tracked: false, ct), ct);

    /// <summary>Every pending proposal's routes, for drawing them on the twin before anyone decides.</summary>
    public async Task<IReadOnlyList<ProposalPreviewDto>> PreviewsAsync(CancellationToken ct)
    {
        var rows = await db.Proposals.AsNoTracking().Where(p => p.Status == ProposalStatus.Pending).OrderByDescending(p => p.ProposedAt).Take(50)
            .Select(p => new { p.Id, p.Number, p.Title, p.TotalCost, p.OptionJson }).ToListAsync(ct);
        return rows.Select(r =>
        {
            var o = JsonSerializer.Deserialize<PlanOptionDto>(r.OptionJson, Json)!;
            return new ProposalPreviewDto(r.Id, r.Number, r.Title, r.TotalCost,
                o.Moves.Select(m => new PreviewMoveDto(m.FromWarehouseId, m.ToWarehouseId, m.Trucks, m.Units)).ToList(),
                o.Purchases.Select(p => p.WarehouseId).Distinct().ToList());
        }).ToList();
    }

    /// <summary>Approves and, in the same transaction, applies the proposal to the network (or records why it no longer can).</summary>
    public async Task<ProposalDetailDto> ApproveAsync(Guid id, DecisionRequest request, CancellationToken ct)
    {
        using var _ = await locks.AcquireAsync(tenant.RequireWorkspace(), ct);
        var proposal = await LoadAsync(id, tracked: true, ct);
        try
        {
            proposal.Approve(RequireUser(), tenant.ActorName, await RoleNameAsync(ct), tenant.ApprovalLimit, request.Comment);
        }
        catch (ApprovalNotAllowedException ex)
        {
            await audit.RecordNowAsync("proposal.approve", "Proposal", id.ToString(), AuditOutcome.Denied, ex.Message, ct);
            throw;
        }

        var ws = await db.Workspaces.SingleAsync(w => w.Id == proposal.WorkspaceId, ct);
        var option = JsonSerializer.Deserialize<PlanOptionDto>(proposal.OptionJson, Json)!;
        IReadOnlyList<SimulationEvent> events = [];
        try
        {
            var (result, e) = await executor.ExecuteAsync(ws, proposal, option, ct);
            proposal.MarkExecuted(ws.Now(time.GetUtcNow()), e.Title, JsonSerializer.Serialize(result, Json));
            events = [e];
            var siblings = proposal.Source == ProposalSource.Directive
                ? db.Proposals.Where(p => p.DirectiveId == proposal.DirectiveId)
                : db.Proposals.Where(p => p.OptimizationRunId == proposal.OptimizationRunId);
            foreach (var other in await siblings.Where(p => p.Id != proposal.Id && p.Status == ProposalStatus.Pending).ToListAsync(ct))
                other.Supersede(proposal.Number);
            audit.Record("proposal.approve", "Proposal", proposal.Id.ToString(), AuditOutcome.Success, detail: request.Comment,
                after: new { proposal.Number, proposal.TotalCost, shipments = result.Shipments.Select(s => s.Number), orders = result.Orders.Select(o => o.Number) });
        }
        catch (ExecutionBlockedException ex)
        {
            proposal.MarkFailed($"Approved, but not executed: {ex.Message}");
            audit.Record("proposal.approve", "Proposal", proposal.Id.ToString(), AuditOutcome.Failed, detail: ex.Message,
                after: new { proposal.Number, proposal.TotalCost });
        }

        await db.SaveChangesAsync(ct);
        await PublishAsync(proposal, ws, events, ct);
        return await DetailAsync(proposal, ct);
    }

    public async Task<ProposalDetailDto> RejectAsync(Guid id, DecisionRequest request, CancellationToken ct)
    {
        var proposal = await LoadAsync(id, tracked: true, ct);
        try
        {
            proposal.Reject(RequireUser(), tenant.ActorName, await RoleNameAsync(ct), tenant.ApprovalLimit, request.Comment ?? "");
        }
        catch (ApprovalNotAllowedException ex)
        {
            await audit.RecordNowAsync("proposal.reject", "Proposal", id.ToString(), AuditOutcome.Denied, ex.Message, ct);
            throw;
        }
        audit.Record("proposal.reject", "Proposal", proposal.Id.ToString(), AuditOutcome.Success, detail: request.Comment, after: new { proposal.Number });
        await db.SaveChangesAsync(ct);
        await notifier.PublishAsync(proposal.WorkspaceId, ToSummary(proposal), ct);
        return await DetailAsync(proposal, ct);
    }

    public async Task<ProposalDetailDto> WithdrawAsync(Guid id, CancellationToken ct)
    {
        var proposal = await LoadAsync(id, tracked: true, ct);
        proposal.Withdraw(RequireUser());
        audit.Record("proposal.withdraw", "Proposal", proposal.Id.ToString(), AuditOutcome.Success, after: new { proposal.Number });
        await db.SaveChangesAsync(ct);
        await notifier.PublishAsync(proposal.WorkspaceId, ToSummary(proposal), ct);
        return await DetailAsync(proposal, ct);
    }

    private async Task PublishAsync(Proposal proposal, Domain.Tenancy.Workspace ws, IReadOnlyList<SimulationEvent> events, CancellationToken ct)
    {
        await notifier.PublishAsync(proposal.WorkspaceId, ToSummary(proposal), ct);
        if (events.Count == 0) return;
        var baseline = await baselines.FindAsync(ws.Id, ct);
        await simulation.PublishAsync(ws.Id, new SimulationTickDto(SimulationService.ToState(ws, baseline?.SimulationTime),
            events.Select(SimulationService.ToDto).ToList()), ct);
    }

    private async Task<Proposal> LoadAsync(Guid id, bool tracked, CancellationToken ct)
    {
        var q = tracked ? db.Proposals : db.Proposals.AsNoTracking();
        return await q.Include(p => p.Decisions).SingleOrDefaultAsync(p => p.Id == id, ct) ?? throw new NotFoundException("Proposal not found.");
    }

    private Guid RequireUser() => tenant.UserId ?? throw new ForbiddenException("A signed-in user is required.");

    private async Task<string> RoleNameAsync(CancellationToken ct)
    {
        var key = tenant.RoleKey;
        return await db.Roles.AsNoTracking().Where(r => r.OrganizationId == tenant.OrganizationId && r.Key == key).Select(r => r.Name).FirstOrDefaultAsync(ct)
               ?? key ?? "member";
    }

    /// <summary>Roles in this organization with approvals.decide and a limit that covers the spend, with how many members of this workspace hold them.</summary>
    private async Task<IReadOnlyList<ApprovalRouteDto>> RoutingAsync(decimal cost, CancellationToken ct)
    {
        var roles = await db.Roles.AsNoTracking()
            .Where(r => r.OrganizationId == tenant.OrganizationId && r.ApprovalLimit >= cost && r.Permissions.Any(p => p.PermissionKey == Permissions.ApprovalsDecide))
            .OrderBy(r => r.ApprovalLimit).Select(r => new { r.Id, r.Name, r.ApprovalLimit }).ToListAsync(ct);
        var ids = roles.Select(r => r.Id).ToList();
        var members = await db.WorkspaceMembers.AsNoTracking().Where(m => ids.Contains(m.RoleId))
            .GroupBy(m => m.RoleId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        return roles.Select(r => new ApprovalRouteDto(r.Name, r.ApprovalLimit, members.GetValueOrDefault(r.Id))).ToList();
    }

    private async Task<ProposalDetailDto> DetailAsync(Proposal p, CancellationToken ct)
    {
        var user = tenant.UserId ?? Guid.Empty;
        var canDecide = tenant.HasPermission(Permissions.ApprovalsDecide);
        var reason = canDecide ? p.CannotDecideReason(user, tenant.ApprovalLimit) : "Your role does not include approvals.decide.";
        return new ProposalDetailDto(ToSummary(p), p.Description, p.PlanHeadline, p.Note, p.PlannedAt,
            JsonSerializer.Deserialize<PlanOptionDto>(p.OptionJson, Json)!,
            JsonSerializer.Deserialize<List<PlanOptionDto>>(p.AlternativesJson, Json)!,
            p.Decisions.OrderBy(d => d.DecidedAt).Select(d => new ProposalDecisionDto(d.Name, d.RoleName, d.ApprovalLimit, d.Decision.ToString(), d.Comment, d.DecidedAt)).ToList(),
            await RoutingAsync(p.TotalCost, ct),
            p.ExecutionJson is null ? null : JsonSerializer.Deserialize<ProposalExecutionDto>(p.ExecutionJson, Json),
            p.ExecutedAtSimulationTime,
            new ProposalPermissionsDto(reason is null, reason, p.IsOpen && p.ProposedByUserId == user && tenant.HasPermission(Permissions.InventoryPropose)));
    }

    public static ProposalSummaryDto ToSummary(Proposal p)
    {
        var decided = p.Decisions.OrderBy(d => d.DecidedAt).LastOrDefault();
        return new ProposalSummaryDto(p.Id, p.Number, p.DirectiveId, p.DirectiveNumber, p.OptionKey, p.Title, p.Status.ToString(), p.TotalCost, p.NetBenefit,
            p.ProposedByUserId, p.ProposedByName, p.ProposedAt, decided?.Name, p.ClosedAt, p.Outcome, p.Source.ToString(), p.OptimizationRunId);
    }
}
