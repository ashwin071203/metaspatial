using Metaspatial.Contracts.Directives;

namespace Metaspatial.Contracts.Proposals;

public sealed record CreateProposalRequest(string OptionKey, string? Note);
public sealed record DecisionRequest(string? Comment);

/// <summary>DirectiveNumber holds the source's number (DIR-… or OPT-…); Source says which. DirectiveId is null for optimisation proposals.</summary>
public sealed record ProposalSummaryDto(Guid Id, string Number, Guid? DirectiveId, string DirectiveNumber, string OptionKey, string Title, string Status,
    decimal TotalCost, decimal NetBenefit, Guid ProposedByUserId, string ProposedBy, DateTimeOffset ProposedAt, string? DecidedBy,
    DateTimeOffset? ClosedAt, string? Outcome, string Source = "Directive", Guid? OptimizationRunId = null);

public sealed record ProposalDecisionDto(string Name, string RoleName, decimal ApprovalLimit, string Decision, string? Comment, DateTimeOffset DecidedAt);

/// <summary>Who can decide: roles with approvals.decide whose limit covers the committed spend, and how many members hold each.</summary>
public sealed record ApprovalRouteDto(string RoleName, decimal ApprovalLimit, int Members);

public sealed record ExecutedShipmentDto(Guid Id, string Number, string FromCode, string ToCode, string Vehicle, int Units, DateTimeOffset PlannedDeparture,
    DateTimeOffset Eta);

public sealed record ExecutedOrderDto(Guid Id, string Number, string WarehouseCode, string Sku, int Units, decimal Cost, DateTimeOffset ExpectedArrival);

public sealed record ProposalExecutionDto(IReadOnlyList<ExecutedShipmentDto> Shipments, IReadOnlyList<ExecutedOrderDto> Orders);

/// <summary>What the caller may do with this proposal (the API enforces the same rules).</summary>
public sealed record ProposalPermissionsDto(bool CanDecide, string? CannotDecideReason, bool CanWithdraw);

public sealed record ProposalDetailDto(ProposalSummaryDto Proposal, string Description, string PlanHeadline, string? Note, DateTimeOffset PlannedAt,
    PlanOptionDto Option, IReadOnlyList<PlanOptionDto> Alternatives, IReadOnlyList<ProposalDecisionDto> Decisions,
    IReadOnlyList<ApprovalRouteDto> Routing, ProposalExecutionDto? Execution, DateTimeOffset? ExecutedAtSimulationTime, ProposalPermissionsDto Viewer);

/// <summary>A pending proposal reduced to what the twin needs to draw it as a ghost.</summary>
public sealed record ProposalPreviewDto(Guid Id, string Number, string Title, decimal TotalCost, IReadOnlyList<PreviewMoveDto> Moves,
    IReadOnlyList<Guid> PurchaseWarehouseIds);

public sealed record PreviewMoveDto(Guid FromWarehouseId, Guid ToWarehouseId, int Trucks, int Units);
