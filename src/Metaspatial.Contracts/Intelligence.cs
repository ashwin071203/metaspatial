namespace Metaspatial.Contracts.Intelligence;

/// <summary>Scope filters are optional; with none, every stock position in the workspace is forecast (up to 2,000).</summary>
public sealed record CreateForecastRequest(int HorizonDays, Guid? WarehouseId = null, string? Category = null, Guid? ProductId = null,
    decimal IntervalLevel = 0.8m, string? Model = null);

public sealed record ForecastRunSummaryDto(Guid Id, string Number, string Status, int HorizonDays, string Scope, string? ForcedModel,
    int PositionsInScope, int PositionsForecast, int PositionsSkipped, int AtRisk, string RequestedBy, DateTimeOffset CreatedAt,
    DateTimeOffset? CompletedAt, string? Error);

public sealed record ModelNoteDto(string Key, string Label, string? Note);
public sealed record SkippedPositionDto(Guid WarehouseId, string WarehouseCode, Guid ProductId, string Sku, int Days, string Reason);

public sealed record ForecastSeriesRowDto(Guid Id, Guid WarehouseId, string WarehouseCode, Guid ProductId, string Sku, string ProductName, string Category,
    string Model, string ModelLabel, decimal? Wape, decimal? MovingAverageWape, int HistoryDays, decimal ForecastUnits, decimal? ForecastUpperUnits,
    int Available, int Inbound, int SafetyStock, int? StockoutDay, int? StockoutDayHigh, int RecommendedOrderUnits, bool WeeklyPattern, int UnusualDays);

public sealed record ForecastRunDto(ForecastRunSummaryDto Run, DateOnly? FirstForecastDay, DateOnly? HistoryFrom, DateOnly? HistoryTo,
    string? InputFingerprint, string? ModelVersion, string? ServiceVersion, decimal IntervalLevel, int? BacktestTestDays, int? BacktestFolds,
    string? BacktestNote, int? ElapsedMs, IReadOnlyList<ModelNoteDto> Models, IReadOnlyList<SkippedPositionDto> Skipped,
    IReadOnlyList<ForecastSeriesRowDto> Series, IReadOnlyList<string> Method);

public sealed record ForecastPointDto(DateOnly Day, decimal Predicted, decimal? Lower, decimal? Upper, decimal? Actual);
public sealed record ModelScoreDto(string Model, string Label, decimal Mae, decimal Rmse, decimal? Wape, decimal? Mase, decimal Bias, int Points, int Folds,
    bool Selected);
public sealed record AttributionDto(string Feature, string Description, decimal MeanAbsContribution, decimal MeanContribution, decimal? MeanValue);
public sealed record UnusualDayDto(DateOnly Day, decimal Units, decimal RobustZ);
public sealed record ActualDto(DateOnly Day, decimal Units);

public sealed record ForecastSeriesDetailDto(ForecastSeriesRowDto Row, string SelectionReason, string? IntervalNote, decimal? WeeklyAcf,
    IReadOnlyList<ActualDto> History, IReadOnlyList<ForecastPointDto> Forecast, IReadOnlyList<ForecastPointDto> Backtest,
    IReadOnlyList<ModelScoreDto> Scores, string? AttributionMethod, decimal? AttributionBase, IReadOnlyList<AttributionDto> Attributions,
    IReadOnlyList<UnusualDayDto> UnusualDays, string ReplenishmentBasis, int LeadTimeDays);

/// <summary>Accuracy per model over the positions where every listed model was backtested (a like-for-like comparison).</summary>
public sealed record ModelComparisonDto(string Model, string Label, int Positions, decimal? Wape, decimal Mae, decimal Rmse, decimal? Mase, decimal Bias,
    int TimesSelected);
public sealed record ForecastEvaluationDto(Guid RunId, string Number, int ComparedPositions, int? TestDays, int? Folds, string? Note,
    IReadOnlyList<ModelComparisonDto> Models, IReadOnlyList<string> Definitions);

public sealed record MlStatusDto(bool Configured, bool Reachable, string? ServiceVersion, string? ForecastModelVersion, string? Solver,
    string? EmbeddingModel, IReadOnlyList<ForecastModelInfoDto> Models, string? Problem);
public sealed record ForecastModelInfoDto(string Key, string Label, int MinHistoryDays, bool Attribution);

// ── Optimisation ─────────────────────────────────────────────────────────────────────────────────────────

/// <summary>Supplier terms the records do not hold (minimum order, capacity for the period, fixed cost per order line). Entered per run.</summary>
public sealed record SupplierTermsDto(Guid SupplierId, int MinOrderUnits = 0, int? CapacityUnits = null, decimal OrderCost = 0);

/// <summary>Kind: transfers | procurement | logistics. Transfers and procurement use a completed forecast (the latest when not given).</summary>
public sealed record CreateOptimizationRequest(string Kind, Guid? ForecastRunId = null, bool RequireFullCoverage = false, decimal? Budget = null,
    int TimeLimitSeconds = 10, IReadOnlyList<SupplierTermsDto>? SupplierTerms = null);

public sealed record OptimizationRunSummaryDto(Guid Id, string Number, string Kind, string Status, string? SolverStatus, bool ProvenOptimal, decimal? Gap,
    decimal? TotalCost, decimal? BaselineCost, decimal? ExpectedSavings, Guid? ForecastRunId, string? ForecastRunNumber, string RequestedBy,
    DateTimeOffset CreatedAt, DateTimeOffset? CompletedAt);

public sealed record OptimizationConstraintDto(string Name, string Detail, int? Count);
public sealed record OptimizationAlternativeDto(string Key, string Title, string Status, decimal? TotalCost, string Detail, IReadOnlyList<string> Infeasibility,
    bool HasPlan);
public sealed record ShortageDto(Guid WarehouseId, string WarehouseCode, Guid ProductId, string Sku, int Units, decimal LostMargin);
public sealed record LogisticsTripDto(string Vehicle, string FromCode, string ToCode, IReadOnlyList<string> Shipments, decimal VolumeM3, decimal? Utilisation,
    decimal DepartureHours, decimal ArrivalHours, decimal Cost);
public sealed record UnassignedDto(string Shipment, IReadOnlyList<string> Reasons);

public sealed record OptimizationRunDto(OptimizationRunSummaryDto Run, int HorizonDays, bool RequireFullCoverage, decimal? Budget, int TimeLimitSeconds,
    string? InputFingerprint, string? InputSummary, string? ObjectiveDescription, string? Scope, IReadOnlyList<OptimizationConstraintDto> Constraints,
    IReadOnlyList<string> Assumptions, IReadOnlyList<string> Binding, IReadOnlyList<string> Infeasibility, string? Explanation, decimal? Objective,
    decimal? BestBound, decimal? SolverSeconds, string? ServiceVersion, string? Error,
    IReadOnlyList<Directives.PlanOptionDto> Plans, IReadOnlyList<OptimizationAlternativeDto> Alternatives, IReadOnlyList<ShortageDto> Shortages,
    IReadOnlyList<LogisticsTripDto> Trips, IReadOnlyList<UnassignedDto> Unassigned, IReadOnlyList<Proposals.ProposalSummaryDto> Proposals,
    bool Proposable, string? ProposableNote);

// ── Predictive digital twin (Monte Carlo) ────────────────────────────────────────────────────────────────

/// <summary>
/// Monte Carlo risk projection. Demand comes from a completed forecast (the latest when not given). Optionally applies one plan:
/// a proposal (ProposalId) or an optimisation plan (OptimizationRunId + OptionKey). Seed makes the run reproducible.
/// </summary>
public sealed record CreateRiskSimulationRequest(Guid? ForecastRunId = null, Guid? WarehouseId = null, int Trials = 500, int? HorizonDays = null,
    decimal DemandShockPercent = 0, int SupplierDelayDays = 0, Guid? ProposalId = null, Guid? OptimizationRunId = null, string? OptionKey = null,
    int? Seed = null);

public sealed record RiskSimulationSummaryDto(Guid Id, string Number, int HorizonDays, int Trials, string? PlanLabel, int Positions, int AtRisk,
    int? AtRiskWithPlan, decimal ExpectedLostUnits, decimal? ExpectedLostUnitsWithPlan, decimal ExpectedLostMargin, decimal? ExpectedLostMarginWithPlan,
    string RequestedBy, DateTimeOffset CreatedAt);

/// <summary>One side (as is, or with the plan) of a position's or site's outcome. Probabilities carry a 95% Monte Carlo margin.</summary>
public sealed record RiskOutcomeDto(decimal StockoutProbability, decimal ProbabilityMargin, decimal ExpectedLostUnits, decimal LostUnitsP90,
    decimal ExpectedLostMargin, int? MedianStockoutDay, decimal EndStockP10, decimal EndStockP50, decimal EndStockP90);

public sealed record RiskPositionDto(Guid WarehouseId, string WarehouseCode, Guid ProductId, string Sku, int Available, int Inbound, decimal ForecastUnits,
    string DemandSource, RiskOutcomeDto AsIs, RiskOutcomeDto? WithPlan);

public sealed record RiskSiteDto(Guid WarehouseId, string WarehouseCode, int Positions, decimal MaxStockoutProbability, decimal? MaxStockoutProbabilityWithPlan,
    int AtRisk, int? AtRiskWithPlan, decimal ExpectedLostUnits, decimal? ExpectedLostUnitsWithPlan, decimal ExpectedLostMargin, decimal? ExpectedLostMarginWithPlan);

public sealed record RiskDayDto(int Day, decimal StockoutProbability, decimal? StockoutProbabilityWithPlan);

public sealed record RiskSimulationDto(RiskSimulationSummaryDto Simulation, Guid? ForecastRunId, string? ForecastRunNumber, Guid? WarehouseId, int Seed,
    decimal DemandShockPercent, int SupplierDelayDays, Guid? ProposalId, Guid? OptimizationRunId, string? OptionKey, string? InputFingerprint, int ElapsedMs,
    IReadOnlyList<string> Method, IReadOnlyList<RiskSiteDto> Sites, IReadOnlyList<RiskPositionDto> Positions, IReadOnlyList<RiskDayDto> Curve,
    IReadOnlyList<Directives.PlannedMoveDto> PlanMoves);
