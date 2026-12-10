using Metaspatial.Application.Abstractions;
using Metaspatial.Contracts.Governance;
using Metaspatial.Domain.Governance;
using Metaspatial.Domain.Intelligence;
using Metaspatial.Domain.Proposals;
using Microsoft.EntityFrameworkCore;

namespace Metaspatial.Application.Governance;

/// <summary>
/// Read-only governance views: the model registry, and the lineage of a decision from prediction to execution. Lineage is assembled
/// from records that already exist (forecast runs, optimisation runs, simulations, the proposal and its approvals); there is no
/// separate approval path for AI output — every AI plan that changes anything goes through the same proposal and approval rules.
/// </summary>
public sealed class GovernanceService(IAppDbContext db)
{
    public async Task<IReadOnlyList<ModelVersionDto>> ModelsAsync(CancellationToken ct) =>
        await db.ModelVersions.AsNoTracking().OrderBy(m => m.Kind).ThenBy(m => m.Key).ThenByDescending(m => m.LastUsedAt)
            .Select(m => new ModelVersionDto(m.Key, m.Version, m.Kind, m.Label, m.Description, m.FirstUsedAt, m.LastUsedAt)).ToListAsync(ct);

    private static string Short(string? fingerprint) => fingerprint is { Length: >= 12 } f ? $"{f[..12]}…" : "not recorded";

    public async Task<DecisionLineageDto> LineageAsync(Guid proposalId, CancellationToken ct)
    {
        var p = await db.Proposals.AsNoTracking().Include(x => x.Decisions).SingleOrDefaultAsync(x => x.Id == proposalId, ct)
                ?? throw new NotFoundException("Proposal not found.");
        var steps = new List<LineageStepDto>();
        var models = new List<string>();

        var run = p.OptimizationRunId is { } rid ? await db.OptimizationRuns.AsNoTracking().SingleOrDefaultAsync(r => r.Id == rid, ct) : null;
        var forecast = run?.ForecastRunId is { } fid ? await db.ForecastRuns.AsNoTracking().SingleOrDefaultAsync(f => f.Id == fid, ct) : null;

        // Predict
        if (forecast is not null)
        {
            steps.Add(new("Predict", "done", $"Demand forecast {forecast.Number}",
                $"{forecast.HorizonDays}-day forecast with backtested model selection; input fingerprint {Short(forecast.InputFingerprint)}.",
                forecast.Number, forecast.Id, forecast.CompletedAt));
            if (forecast.ModelVersion is { } mv) models.Add($"Forecast models {mv}");
        }
        else if (p.Source == ProposalSource.Directive)
            steps.Add(new("Predict", "done", "Directive projection", "Demand projected from recorded average daily demand over the directive's horizon (deterministic).",
                p.DirectiveNumber, p.DirectiveId, p.PlannedAt));
        else steps.Add(new("Predict", "skipped", "No stored forecast", "The optimisation used recorded average daily demand.", null, null, null));

        // Optimize
        if (run is not null)
        {
            var proof = run.ProvenOptimal ? "proven optimal" : run.SolverStatus == "FEASIBLE" ? $"feasible, not proven optimal (gap {run.Gap:P1})" : run.SolverStatus ?? "unknown";
            steps.Add(new("Optimize", run.Feasible ? "done" : "failed", $"{run.Kind} optimisation {run.Number}",
                $"OR-Tools CP-SAT: {proof}. Input fingerprint {Short(run.InputFingerprint)}.", run.Number, run.Id, run.CompletedAt));
            models.Add($"OR-Tools CP-SAT via ML service {run.ServiceVersion ?? "(version not reported)"}");
        }
        else
            steps.Add(new("Optimize", "done", $"Option “{p.Title}”", p.OptionKey == "optimised"
                ? "Transfers chosen by the CP-SAT solver inside the directive workforce, costed alongside the heuristic options."
                : "Costed heuristic option built by the directive workforce agents.", p.DirectiveNumber, p.DirectiveId, p.PlannedAt));

        // Simulate
        var runId = run?.Id;
        var sims = await db.RiskSimulations.AsNoTracking()
            .Where(s => s.ProposalId == p.Id || (runId != null && s.OptimizationRunId == runId && s.OptionKey == p.OptionKey))
            .OrderByDescending(s => s.CreatedAt).ToListAsync(ct);
        if (sims.FirstOrDefault() is { } sim)
            steps.Add(new("Simulate", "done", $"Monte Carlo {sim.Number}",
                $"{sim.Trials:N0} trials (seed {sim.Seed}): positions at risk {sim.AtRisk} as is → {sim.AtRiskWithPlan?.ToString() ?? "?"} with the plan; " +
                $"expected lost units {sim.ExpectedLostUnits:N0} → {sim.ExpectedLostUnitsWithPlan?.ToString("N0") ?? "?"}{(sims.Count > 1 ? $" ({sims.Count} runs; latest shown)" : "")}.",
                sim.Number, sim.Id, sim.CreatedAt));
        else steps.Add(new("Simulate", "skipped", "Not simulated", "No Monte Carlo run has tested this plan. Run one from Risk Simulation before approving if risk matters.", null, null, null));

        // Explain
        steps.Add(new("Explain", "done", "Explanation", run?.Explanation ?? p.PlanHeadline, null, null, null));

        // Validate: re-validation happens at execution; failures are recorded on the proposal.
        steps.Add(p.Status switch
        {
            ProposalStatus.Failed => new("Validate", "failed", "Re-validation failed at execution", p.Outcome ?? "The plan no longer fits current stock or fleet.", null, null, p.ClosedAt),
            ProposalStatus.Executed => new("Validate", "done", "Re-validated at execution", "Stock, trucks and suppliers were checked again against current records before anything changed.", null, null, p.ClosedAt),
            ProposalStatus.Pending => new("Validate", "pending", "Re-validated at execution", "Stock, trucks and suppliers are checked again when the plan is approved.", null, null, null),
            _ => new("Validate", "skipped", "Not validated", "The proposal was closed before execution.", null, null, null),
        });

        // Approve
        var decisions = p.Decisions.OrderBy(d => d.DecidedAt).ToList();
        if (decisions.Count == 0)
            steps.Add(new("Approve", p.Status == ProposalStatus.Pending ? "pending" : "skipped", p.Status == ProposalStatus.Pending ? "Awaiting approval" : $"{p.Status} without a decision",
                $"Proposed by {p.ProposedByName}; the proposer cannot approve their own plan.", p.Number, p.Id, p.ProposedAt));
        foreach (var d in decisions)
            steps.Add(new("Approve", d.Decision == DecisionKind.Approved ? "done" : "failed", $"{d.Decision} by {d.Name} ({d.RoleName})",
                $"Approval limit {d.ApprovalLimit:N0}; plan cost {p.TotalCost:N0}.{(d.Comment is { Length: > 0 } c ? $" “{c}”" : "")}", p.Number, p.Id, d.DecidedAt));

        // Execute
        steps.Add(p.Status switch
        {
            ProposalStatus.Executed => new("Execute", "done", "Executed", p.Outcome ?? "Shipments and orders created.", p.Number, p.Id, p.ClosedAt),
            ProposalStatus.Pending => new("Execute", "pending", "Not executed", "Nothing changes until the plan is approved.", null, null, null),
            _ => new("Execute", p.Status == ProposalStatus.Failed ? "failed" : "skipped", p.Status.ToString(), p.Outcome ?? "Nothing was changed.", null, null, p.ClosedAt),
        });

        return new DecisionLineageDto(p.Id, p.Number, p.Title, p.Source.ToString(), p.Status.ToString(), steps, models);
    }

    /// <summary>Registers (or touches) a model version when it produces a stored result. Saved with the caller's unit of work.</summary>
    public static async Task TouchAsync(IAppDbContext db, string key, string version, string kind, string label, string description, DateTimeOffset now, CancellationToken ct)
    {
        key = key.Length > 64 ? key[..64] : key;
        version = version.Length > 32 ? version[..32] : version;
        var existing = db.ModelVersions.Local.FirstOrDefault(m => m.Key == key && m.Version == version)
                       ?? await db.ModelVersions.SingleOrDefaultAsync(m => m.Key == key && m.Version == version, ct);
        if (existing is null) db.ModelVersions.Add(new ModelVersion(key, version, kind, label, description, now));
        else existing.Touch(now);
    }
}
