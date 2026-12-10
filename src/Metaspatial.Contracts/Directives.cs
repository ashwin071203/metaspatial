using System.Text.Json;

namespace Metaspatial.Contracts.Directives;

/// <summary>Structured requirements extracted from a directive. Intent: replenish | surge | rebalance | assess.</summary>
public sealed record DirectiveRequirements(string Intent, IReadOnlyList<string> WarehouseCodes, IReadOnlyList<string> Categories,
    IReadOnlyList<string> Skus, int HorizonDays, decimal? BudgetInr, decimal? DemandSurgePercent, bool Urgent);

/// <summary>A span of the directive text and what it was understood as (kind: intent | site | category | sku | horizon | budget | surge | urgency).</summary>
public sealed record InterpretedToken(string Kind, string Text, string Label);

/// <summary>Source: "rules" (built-in parser) or "ai" (a language model's reading, validated by the server). Model is set for "ai".</summary>
public sealed record DirectiveInterpretationDto(DirectiveRequirements Requirements, string IntentLabel, string Restatement,
    IReadOnlyList<InterpretedToken> Tokens, IReadOnlyList<string> Notes, bool IsActionable, string? Problem, string Source = "rules", string? Model = null);

/// <summary>UseAi submits the AI reading of the text (the one previewed, or a fresh one) instead of the rule-based reading.</summary>
public sealed record DirectiveTextRequest(string Text, bool UseAi = false);

/// <summary>Whether AI reading is available on this server, and with which model.</summary>
public sealed record AssistantStatusDto(bool Enabled, string? Model);

public sealed record DirectiveSummaryDto(Guid Id, string Number, string Text, string Intent, string Status, string SubmittedBy,
    DateTimeOffset SubmittedAt, DateTimeOffset SimulationTime, DateTimeOffset? CompletedAt, string? Summary, string? Error,
    int TasksDone, int TasksTotal);

public sealed record AgentTaskDto(Guid Id, int Sequence, string Key, string Agent, string Title, IReadOnlyList<string> DependsOn, string Status,
    int Attempts, int MaxAttempts, int BudgetMs, DateTimeOffset? StartedAt, DateTimeOffset? FinishedAt, int? DurationMs, string? Summary,
    string? Error, JsonElement? Output);

public sealed record DirectiveDetailDto(DirectiveSummaryDto Directive, DirectiveInterpretationDto Interpretation, IReadOnlyList<AgentTaskDto> Tasks,
    PlanDto? Plan);

// ── Plan (the supervisor's recommendation) ────────────────────────────────────────────────────────────────

/// <summary>Stock position at risk over the horizon. Days are 0-based offsets from the directive's simulation time.</summary>
public sealed record PositionRiskDto(Guid WarehouseId, string WarehouseCode, Guid ProductId, string Sku, string ProductName, int Available,
    int Inbound, decimal ForecastUnits, int SafetyStock, int? SafetyBreachDay, int? StockoutDay, int Shortfall, int ProjectedLostUnits);

public sealed record MoveLineDto(Guid ProductId, string Sku, int Units);

public sealed record PlannedMoveDto(Guid FromWarehouseId, string FromCode, Guid ToWarehouseId, string ToCode, Guid LaneId, int Trucks,
    int Units, decimal Value, decimal VolumeM3, DateTimeOffset Departure, DateTimeOffset Eta, decimal Cost, IReadOnlyList<MoveLineDto> Lines);

/// <summary>SupplierId/SupplierCode are set when an optimiser chose the supplier; agent plans leave them empty.</summary>
public sealed record PlannedPurchaseDto(Guid WarehouseId, string WarehouseCode, Guid ProductId, string Sku, int Units, decimal Cost,
    DateTimeOffset ExpectedArrival, Guid? SupplierId = null, string? SupplierCode = null);

public sealed record PlanOptionDto(string Key, string Title, string Description, IReadOnlyList<PlannedMoveDto> Moves,
    IReadOnlyList<PlannedPurchaseDto> Purchases, decimal TransportCost, decimal PurchaseCost, decimal TotalCost, int UnitsMoved,
    int LostUnits, decimal LostMargin, decimal MarginProtected, decimal NetBenefit, bool WithinBudget, bool Recommended,
    IReadOnlyList<string> Caveats);

public sealed record PlanDto(string Headline, string Rationale, string? RecommendedOptionKey, IReadOnlyList<PlanOptionDto> Options,
    IReadOnlyList<Guid> AffectedWarehouseIds, IReadOnlyList<PositionRiskDto> Risks, IReadOnlyList<string> Assumptions);
