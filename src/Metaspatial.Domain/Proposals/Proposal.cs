using Metaspatial.Domain.Common;

namespace Metaspatial.Domain.Proposals;

/// <summary>
/// Pending → Executed (approved and applied to the network) | Failed (approved, but no longer executable) |
/// Rejected | Withdrawn (by the proposer) | Superseded (another proposal from the same directive was executed).
/// </summary>
public enum ProposalStatus { Pending, Executed, Failed, Rejected, Withdrawn, Superseded }

public enum DecisionKind { Approved, Rejected }

/// <summary>Where a proposal's plan came from: a directive's agent plan, or an optimisation run.</summary>
public enum ProposalSource { Directive, Optimization }

/// <summary>
/// A plan option put forward for approval. It snapshots the chosen option and its competitors at proposal time.
/// Approval rules live here so no caller can bypass them: the proposer can never decide their own proposal
/// (segregation of duties), and an approver's role limit must cover the committed spend.
/// </summary>
public sealed class Proposal : Entity, IWorkspaceScoped
{
    public const int MaxNoteLength = 500;

    private Proposal() { }

    public Proposal(Guid workspaceId, string number, Guid directiveId, string directiveNumber, string optionKey, string title, string description,
        string planHeadline, string optionJson, string alternativesJson, decimal totalCost, decimal netBenefit, string? note,
        Guid proposedByUserId, string proposedByName, DateTimeOffset plannedAt)
        : this(workspaceId, number, ProposalSource.Directive, directiveId, directiveNumber, optionKey, title, description, planHeadline, optionJson,
            alternativesJson, totalCost, netBenefit, note, proposedByUserId, proposedByName, plannedAt) { }

    /// <summary>A proposal from an optimisation run. The same approval rules (limits, segregation of duties, re-validation at execution) apply.</summary>
    public static Proposal FromOptimization(Guid workspaceId, string number, Guid runId, string runNumber, string optionKey, string title, string description,
        string planHeadline, string optionJson, string alternativesJson, decimal totalCost, decimal netBenefit, string? note,
        Guid proposedByUserId, string proposedByName, DateTimeOffset plannedAt) =>
        new(workspaceId, number, ProposalSource.Optimization, runId, runNumber, optionKey, title, description, planHeadline, optionJson, alternativesJson,
            totalCost, netBenefit, note, proposedByUserId, proposedByName, plannedAt);

    private Proposal(Guid workspaceId, string number, ProposalSource source, Guid sourceId, string sourceNumber, string optionKey, string title,
        string description, string planHeadline, string optionJson, string alternativesJson, decimal totalCost, decimal netBenefit, string? note,
        Guid proposedByUserId, string proposedByName, DateTimeOffset plannedAt)
    {
        if (totalCost < 0) throw new DomainException("A proposal cannot have a negative cost.");
        if (note is { Length: > MaxNoteLength }) throw new DomainException($"Notes are limited to {MaxNoteLength} characters.");
        WorkspaceId = workspaceId;
        Number = number;
        Source = source;
        if (source == ProposalSource.Directive) DirectiveId = sourceId; else OptimizationRunId = sourceId;
        DirectiveNumber = sourceNumber;
        OptionKey = optionKey;
        Title = title;
        Description = description;
        PlanHeadline = planHeadline;
        OptionJson = optionJson;
        AlternativesJson = alternativesJson;
        TotalCost = totalCost;
        NetBenefit = netBenefit;
        Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        ProposedByUserId = proposedByUserId;
        ProposedByName = proposedByName;
        ProposedAt = DateTimeOffset.UtcNow;
        PlannedAt = plannedAt;
        Status = ProposalStatus.Pending;
    }

    public Guid WorkspaceId { get; private set; }
    public string Number { get; private set; } = "";
    public ProposalSource Source { get; private set; }
    /// <summary>Set when Source is Directive.</summary>
    public Guid? DirectiveId { get; private set; }
    /// <summary>Set when Source is Optimization.</summary>
    public Guid? OptimizationRunId { get; private set; }
    /// <summary>The source's number (DIR-… or OPT-…). The column keeps its original name.</summary>
    public string DirectiveNumber { get; private set; } = "";
    public Guid SourceId => DirectiveId ?? OptimizationRunId ?? Guid.Empty;
    public string OptionKey { get; private set; } = "";
    public string Title { get; private set; } = "";
    public string Description { get; private set; } = "";
    public string PlanHeadline { get; private set; } = "";
    public string OptionJson { get; private set; } = "{}";
    public string AlternativesJson { get; private set; } = "[]";
    public decimal TotalCost { get; private set; }
    public decimal NetBenefit { get; private set; }
    public string? Note { get; private set; }
    public Guid ProposedByUserId { get; private set; }
    public string ProposedByName { get; private set; } = "";
    public DateTimeOffset ProposedAt { get; private set; }

    /// <summary>Simulation time the underlying plan was computed at.</summary>
    public DateTimeOffset PlannedAt { get; private set; }
    public ProposalStatus Status { get; private set; }
    public DateTimeOffset? ClosedAt { get; private set; }
    public DateTimeOffset? ExecutedAtSimulationTime { get; private set; }
    public string? ExecutionJson { get; private set; }
    public string? Outcome { get; private set; }
    public List<ProposalDecision> Decisions { get; private set; } = [];

    public bool IsOpen => Status == ProposalStatus.Pending;

    /// <summary>Why this approver may not decide this proposal, or null if they may.</summary>
    public string? CannotDecideReason(Guid userId, decimal approvalLimit)
    {
        if (!IsOpen) return $"{Number} is {Status.ToString().ToLowerInvariant()}; it can no longer be decided.";
        if (userId == ProposedByUserId) return "You proposed this, so someone else must decide it (segregation of duties).";
        if (approvalLimit < TotalCost) return $"Your role's approval limit (₹{approvalLimit:N0}) is below this proposal's committed spend (₹{TotalCost:N0}).";
        return null;
    }

    public ProposalDecision Approve(Guid userId, string name, string roleName, decimal approvalLimit, string? comment)
    {
        Guard(userId, approvalLimit);
        var d = new ProposalDecision(Id, userId, name, roleName, approvalLimit, DecisionKind.Approved, comment);
        Decisions.Add(d);
        return d;
    }

    public ProposalDecision Reject(Guid userId, string name, string roleName, decimal approvalLimit, string comment)
    {
        if (string.IsNullOrWhiteSpace(comment)) throw new DomainException("Say why the proposal is rejected so the proposer can act on it.");
        Guard(userId, approvalLimit);
        var d = new ProposalDecision(Id, userId, name, roleName, approvalLimit, DecisionKind.Rejected, comment);
        Decisions.Add(d);
        Close(ProposalStatus.Rejected, comment.Trim());
        return d;
    }

    /// <summary>Records the result of applying an approved proposal to the network.</summary>
    public void MarkExecuted(DateTimeOffset simulationTime, string summary, string executionJson)
    {
        RequireApproved();
        ExecutedAtSimulationTime = simulationTime;
        ExecutionJson = executionJson;
        Close(ProposalStatus.Executed, summary);
    }

    /// <summary>Approved, but the network has moved on and the plan can no longer be applied as approved. Nothing was changed.</summary>
    public void MarkFailed(string reason)
    {
        RequireApproved();
        Close(ProposalStatus.Failed, reason);
    }

    public void Withdraw(Guid userId)
    {
        if (!IsOpen) throw new DomainException($"{Number} is no longer pending.");
        if (userId != ProposedByUserId) throw new DomainException("Only the person who proposed this can withdraw it.");
        Close(ProposalStatus.Withdrawn, "Withdrawn by the proposer.");
    }

    public void Supersede(string byNumber)
    {
        if (!IsOpen) return;
        Close(ProposalStatus.Superseded, $"Superseded: {byNumber} from the same {(Source == ProposalSource.Directive ? "directive" : "optimisation run")} was executed.");
    }

    private void Guard(Guid userId, decimal approvalLimit)
    {
        if (CannotDecideReason(userId, approvalLimit) is { } reason)
        {
            if (!IsOpen) throw new DomainException(reason);
            throw new ApprovalNotAllowedException(reason);
        }
    }

    private void RequireApproved()
    {
        if (!IsOpen || Decisions.LastOrDefault()?.Decision != DecisionKind.Approved)
            throw new DomainException($"{Number} has not been approved.");
    }

    private void Close(ProposalStatus status, string? outcome)
    {
        Status = status;
        Outcome = outcome is { Length: > 500 } ? outcome[..500] : outcome;
        ClosedAt = DateTimeOffset.UtcNow;
    }
}

/// <summary>An approver tried to decide something the rules do not allow them to (own proposal, or above their limit).</summary>
public sealed class ApprovalNotAllowedException(string message) : Exception(message);

public sealed class ProposalDecision : Entity
{
    private ProposalDecision() { }

    internal ProposalDecision(Guid proposalId, Guid userId, string name, string roleName, decimal approvalLimit, DecisionKind decision, string? comment)
    {
        if (comment is { Length: > Proposal.MaxNoteLength }) throw new DomainException($"Comments are limited to {Proposal.MaxNoteLength} characters.");
        ProposalId = proposalId;
        UserId = userId;
        Name = name;
        RoleName = roleName;
        ApprovalLimit = approvalLimit;
        Decision = decision;
        Comment = string.IsNullOrWhiteSpace(comment) ? null : comment.Trim();
        DecidedAt = DateTimeOffset.UtcNow;
    }

    public Guid ProposalId { get; private set; }
    public Guid UserId { get; private set; }
    public string Name { get; private set; } = "";
    public string RoleName { get; private set; } = "";

    /// <summary>The approver's limit at the time of the decision (limits can change later).</summary>
    public decimal ApprovalLimit { get; private set; }
    public DecisionKind Decision { get; private set; }
    public string? Comment { get; private set; }
    public DateTimeOffset DecidedAt { get; private set; }
}
