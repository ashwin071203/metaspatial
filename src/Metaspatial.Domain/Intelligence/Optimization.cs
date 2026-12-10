using Metaspatial.Domain.Common;

namespace Metaspatial.Domain.Intelligence;

public enum OptimizationKind { Transfers, Procurement, Logistics }

/// <summary>
/// One run of a mathematical optimiser (OR-Tools CP-SAT in the ML service) over this workspace's recorded data.
/// The run stores exactly what was sent (fingerprinted), the solver's status as reported, whether optimality was proven,
/// and the plans it produced. It changes nothing in the network: a plan takes effect only as an approved proposal.
/// </summary>
public sealed class OptimizationRun : Entity, IWorkspaceScoped
{
    public const int MaxTimeLimitSeconds = 60;
    private OptimizationRun() { }

    public OptimizationRun(Guid workspaceId, string number, OptimizationKind kind, Guid? forecastRunId, int horizonDays, bool requireFullCoverage,
        decimal? budget, int timeLimitSeconds, string parametersJson, Guid requestedByUserId, string requestedByName, DateTimeOffset now)
    {
        if (horizonDays is < 1 or > 90) throw new DomainException("The horizon must be 1–90 days.");
        if (budget is <= 0) throw new DomainException("A budget, when given, must be positive.");
        if (timeLimitSeconds is < 1 or > MaxTimeLimitSeconds) throw new DomainException($"The solver time limit must be 1–{MaxTimeLimitSeconds} seconds.");
        WorkspaceId = workspaceId;
        Number = number;
        Kind = kind;
        ForecastRunId = forecastRunId;
        HorizonDays = horizonDays;
        RequireFullCoverage = requireFullCoverage;
        Budget = budget;
        TimeLimitSeconds = timeLimitSeconds;
        ParametersJson = parametersJson;
        RequestedByUserId = requestedByUserId;
        RequestedByName = requestedByName;
        CreatedAt = now;
        Status = RunStatus.Running;
    }

    public Guid WorkspaceId { get; private set; }
    public string Number { get; private set; } = "";
    public OptimizationKind Kind { get; private set; }
    public RunStatus Status { get; private set; }
    /// <summary>The forecast whose demand the run used (transfers and procurement).</summary>
    public Guid? ForecastRunId { get; private set; }
    public int HorizonDays { get; private set; }
    public bool RequireFullCoverage { get; private set; }
    public decimal? Budget { get; private set; }
    public int TimeLimitSeconds { get; private set; }
    /// <summary>Run inputs that are not records (supplier MOQs and capacities, etc.).</summary>
    public string ParametersJson { get; private set; } = "{}";
    public Guid RequestedByUserId { get; private set; }
    public string RequestedByName { get; private set; } = "";
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? CompletedAt { get; private set; }

    /// <summary>Exactly what was sent to the solver, and its SHA-256.</summary>
    public string? InputJson { get; private set; }
    public string? InputFingerprint { get; private set; }
    public string? InputSummary { get; private set; }

    /// <summary>The solver's own status: OPTIMAL, FEASIBLE, INFEASIBLE, MODEL_INVALID or UNKNOWN.</summary>
    public string? SolverStatus { get; private set; }
    public bool ProvenOptimal { get; private set; }
    public decimal? Gap { get; private set; }
    public decimal? Objective { get; private set; }
    public decimal? BestBound { get; private set; }
    public decimal? TotalCost { get; private set; }
    public decimal? BaselineCost { get; private set; }
    public decimal? ExpectedSavings { get; private set; }
    public string? Explanation { get; private set; }
    public decimal? SolverSeconds { get; private set; }
    public string? ServiceVersion { get; private set; }
    /// <summary>The solver's full response document.</summary>
    public string? ResultJson { get; private set; }
    /// <summary>The plans as approval-ready options (transfers and procurement); null when the run is advisory only.</summary>
    public string? PlansJson { get; private set; }
    public string? Error { get; private set; }

    public bool Feasible => SolverStatus is "OPTIMAL" or "FEASIBLE";

    public void SetInput(string inputJson, string fingerprint, string summary)
    {
        InputJson = inputJson;
        InputFingerprint = fingerprint;
        InputSummary = summary;
    }

    public void Complete(DateTimeOffset now, string solverStatus, bool provenOptimal, decimal? gap, decimal? objective, decimal? bestBound, decimal? totalCost,
        decimal? baselineCost, decimal? expectedSavings, string? explanation, decimal? solverSeconds, string? serviceVersion, string resultJson, string? plansJson)
    {
        if (Status != RunStatus.Running) throw new DomainException($"{Number} is not running.");
        // A plan is "optimal" only when the solver proved it; never inferred.
        if (provenOptimal && solverStatus != "OPTIMAL") throw new DomainException("Only an OPTIMAL solver status proves optimality.");
        Status = RunStatus.Completed;
        CompletedAt = now;
        SolverStatus = solverStatus;
        ProvenOptimal = provenOptimal;
        Gap = gap;
        Objective = objective;
        BestBound = bestBound;
        TotalCost = totalCost;
        BaselineCost = baselineCost;
        ExpectedSavings = expectedSavings;
        Explanation = explanation is { Length: > 2000 } ? explanation[..2000] : explanation;
        SolverSeconds = solverSeconds;
        ServiceVersion = serviceVersion;
        ResultJson = resultJson;
        PlansJson = plansJson;
    }

    public void Fail(DateTimeOffset now, string error)
    {
        Status = RunStatus.Failed;
        CompletedAt = now;
        Error = error.Length > 1000 ? error[..1000] : error;
    }
}
