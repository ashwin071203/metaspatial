namespace Metaspatial.Contracts.Governance;

public sealed record ModelVersionDto(string Key, string Version, string Kind, string Label, string Description, DateTimeOffset FirstUsedAt, DateTimeOffset LastUsedAt);

/// <summary>
/// One stage of a decision's lifecycle (Predict → Optimize → Simulate → Explain → Validate → Approve → Execute), assembled from
/// the stored records. Status: done | skipped | pending | failed. Reference is the record's number (e.g. FC-0003), when there is one.
/// </summary>
public sealed record LineageStepDto(string Stage, string Status, string Title, string Detail, string? Reference, Guid? ReferenceId, DateTimeOffset? At);

public sealed record DecisionLineageDto(Guid ProposalId, string ProposalNumber, string Title, string Source, string Status, IReadOnlyList<LineageStepDto> Steps,
    IReadOnlyList<string> Models);
