using Metaspatial.Domain.Common;

namespace Metaspatial.Domain.Intelligence;

/// <summary>
/// A Monte Carlo projection of stock positions: demand drawn from a stored forecast's uncertainty, arrivals delayed as recorded
/// deliveries have been, optionally with a plan (a proposal or an optimisation plan) applied on the same random draws so the
/// two can be compared like for like. Seeded, so a run can be reproduced exactly. It changes nothing.
/// </summary>
public sealed class RiskSimulation : Entity, IWorkspaceScoped
{
    public const int MaxTrials = 5000;
    public const long MaxWork = 40_000_000; // trials × positions × days
    private RiskSimulation() { }

    public RiskSimulation(Guid workspaceId, string number, Guid? forecastRunId, Guid? warehouseId, int horizonDays, int trials, int seed,
        decimal demandShockPercent, int supplierDelayDays, Guid? proposalId, Guid? optimizationRunId, string? optionKey, string? planLabel,
        Guid requestedByUserId, string requestedByName, DateTimeOffset now)
    {
        if (horizonDays is < 1 or > 90) throw new DomainException("The horizon must be 1–90 days.");
        if (trials is < 100 or > MaxTrials) throw new DomainException($"Trials must be between 100 and {MaxTrials:N0}.");
        if (demandShockPercent is < -90 or > 500) throw new DomainException("The demand shock must be between −90% and +500%.");
        if (supplierDelayDays is < 0 or > 60) throw new DomainException("The added supplier delay must be 0–60 days.");
        if (proposalId is not null && optimizationRunId is not null) throw new DomainException("Simulate one plan at a time.");
        WorkspaceId = workspaceId;
        Number = number;
        ForecastRunId = forecastRunId;
        WarehouseId = warehouseId;
        HorizonDays = horizonDays;
        Trials = trials;
        Seed = seed;
        DemandShockPercent = demandShockPercent;
        SupplierDelayDays = supplierDelayDays;
        ProposalId = proposalId;
        OptimizationRunId = optimizationRunId;
        OptionKey = optionKey;
        PlanLabel = planLabel;
        RequestedByUserId = requestedByUserId;
        RequestedByName = requestedByName;
        CreatedAt = now;
    }

    public Guid WorkspaceId { get; private set; }
    public string Number { get; private set; } = "";
    public Guid? ForecastRunId { get; private set; }
    public Guid? WarehouseId { get; private set; }
    public int HorizonDays { get; private set; }
    public int Trials { get; private set; }
    public int Seed { get; private set; }
    public decimal DemandShockPercent { get; private set; }
    public int SupplierDelayDays { get; private set; }
    public Guid? ProposalId { get; private set; }
    public Guid? OptimizationRunId { get; private set; }
    public string? OptionKey { get; private set; }
    public string? PlanLabel { get; private set; }
    public Guid RequestedByUserId { get; private set; }
    public string RequestedByName { get; private set; } = "";
    public DateTimeOffset CreatedAt { get; private set; }

    public string? InputFingerprint { get; private set; }
    public int Positions { get; private set; }
    public int AtRisk { get; private set; }
    public int? AtRiskWithPlan { get; private set; }
    public decimal ExpectedLostUnits { get; private set; }
    public decimal? ExpectedLostUnitsWithPlan { get; private set; }
    public decimal ExpectedLostMargin { get; private set; }
    public decimal? ExpectedLostMarginWithPlan { get; private set; }
    public int ElapsedMs { get; private set; }
    /// <summary>Method notes: which uncertainty sources were modelled and from how much evidence.</summary>
    public string MethodJson { get; private set; } = "[]";
    /// <summary>Per-site and per-position results.</summary>
    public string ResultJson { get; private set; } = "{}";

    public void Complete(string fingerprint, int positions, int atRisk, int? atRiskWithPlan, decimal lostUnits, decimal? lostUnitsWithPlan, decimal lostMargin,
        decimal? lostMarginWithPlan, int elapsedMs, string methodJson, string resultJson)
    {
        InputFingerprint = fingerprint;
        Positions = positions;
        AtRisk = atRisk;
        AtRiskWithPlan = atRiskWithPlan;
        ExpectedLostUnits = lostUnits;
        ExpectedLostUnitsWithPlan = lostUnitsWithPlan;
        ExpectedLostMargin = lostMargin;
        ExpectedLostMarginWithPlan = lostMarginWithPlan;
        ElapsedMs = elapsedMs;
        MethodJson = methodJson;
        ResultJson = resultJson;
    }
}
