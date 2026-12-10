using Metaspatial.Domain.Common;

namespace Metaspatial.Domain.Directives;

public enum AgentKind { Supervisor, Demand, Inventory, Logistics, Procurement, Finance }
public enum AgentTaskStatus { Pending, Running, Succeeded, Failed, Skipped }

/// <summary>One node in a directive's task graph: a single agent's piece of work, with its budget, attempts and result.</summary>
public sealed class AgentTask : Entity, IWorkspaceScoped
{
    private AgentTask() { }

    internal AgentTask(Guid workspaceId, Guid directiveId, int sequence, string key, AgentKind agent, string title,
        IReadOnlyList<string> dependsOn, int budgetMs, int maxAttempts)
    {
        if (budgetMs is < 100 or > 60_000) throw new DomainException("Task budget must be between 100 ms and 60 s.");
        if (maxAttempts is < 1 or > 5) throw new DomainException("Tasks may be attempted 1–5 times.");
        WorkspaceId = workspaceId;
        DirectiveId = directiveId;
        Sequence = sequence;
        Key = key;
        Agent = agent;
        Title = title;
        DependsOn = [.. dependsOn];
        BudgetMs = budgetMs;
        MaxAttempts = maxAttempts;
        Status = AgentTaskStatus.Pending;
    }

    public Guid WorkspaceId { get; private set; }
    public Guid DirectiveId { get; private set; }
    public int Sequence { get; private set; }
    public string Key { get; private set; } = "";
    public AgentKind Agent { get; private set; }
    public string Title { get; private set; } = "";
    public string[] DependsOn { get; private set; } = [];
    public AgentTaskStatus Status { get; private set; }
    public int Attempts { get; private set; }
    public int MaxAttempts { get; private set; }

    /// <summary>Wall-clock budget per attempt; an attempt that exceeds it is cancelled and counts as a failure.</summary>
    public int BudgetMs { get; private set; }
    public DateTimeOffset? StartedAt { get; private set; }
    public DateTimeOffset? FinishedAt { get; private set; }
    public int? DurationMs { get; private set; }
    public string? Summary { get; private set; }
    public string? OutputJson { get; private set; }
    public string? Error { get; private set; }

    public bool IsFinished => Status is AgentTaskStatus.Succeeded or AgentTaskStatus.Failed or AgentTaskStatus.Skipped;

    public void Begin()
    {
        if (Status != AgentTaskStatus.Pending) throw new DomainException($"Task {Key} cannot start from {Status}.");
        Status = AgentTaskStatus.Running;
        Attempts++;
        StartedAt ??= DateTimeOffset.UtcNow;
    }

    public void Succeed(string summary, string outputJson, int durationMs)
    {
        if (Status != AgentTaskStatus.Running) throw new DomainException($"Task {Key} is not running.");
        Status = AgentTaskStatus.Succeeded;
        Summary = summary;
        OutputJson = outputJson;
        DurationMs = durationMs;
        Error = null;
        FinishedAt = DateTimeOffset.UtcNow;
    }

    /// <summary>Records a failed attempt. Returns true if the task will be retried (never for non-retryable failures).</summary>
    public bool FailAttempt(string error, int durationMs, bool retryable = true)
    {
        if (Status != AgentTaskStatus.Running) throw new DomainException($"Task {Key} is not running.");
        Error = error.Length > 500 ? error[..500] : error;
        DurationMs = durationMs;
        if (retryable && Attempts < MaxAttempts)
        {
            Status = AgentTaskStatus.Pending;
            return true;
        }
        Status = AgentTaskStatus.Failed;
        FinishedAt = DateTimeOffset.UtcNow;
        return false;
    }

    public void Skip(string reason)
    {
        if (IsFinished) return;
        Status = AgentTaskStatus.Skipped;
        Summary = reason;
        FinishedAt = DateTimeOffset.UtcNow;
    }
}
