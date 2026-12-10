using Metaspatial.Domain.Common;

namespace Metaspatial.Domain.Directives;

public enum DirectiveStatus { Queued, Running, Completed, Failed }

/// <summary>
/// A plain-language instruction to the AI workforce, its structured interpretation, and the plan the agents produced.
/// The plan is a recommendation; nothing here changes operations.
/// </summary>
public sealed class Directive : Entity, IWorkspaceScoped
{
    public const int MaxTextLength = 500;

    private Directive() { }

    public Directive(Guid workspaceId, string number, string text, string interpretationJson, Guid submittedByUserId, string submittedByName,
        DateTimeOffset simulationTime)
    {
        if (string.IsNullOrWhiteSpace(text)) throw new DomainException("A directive needs some text.");
        if (text.Length > MaxTextLength) throw new DomainException($"Directives are limited to {MaxTextLength} characters.");
        WorkspaceId = workspaceId;
        Number = number;
        Text = text.Trim();
        InterpretationJson = interpretationJson;
        SubmittedByUserId = submittedByUserId;
        SubmittedByName = submittedByName;
        SubmittedAt = DateTimeOffset.UtcNow;
        SimulationTime = simulationTime;
        Status = DirectiveStatus.Queued;
    }

    public Guid WorkspaceId { get; private set; }
    public string Number { get; private set; } = "";
    public string Text { get; private set; } = "";
    public string InterpretationJson { get; private set; } = "{}";
    public DirectiveStatus Status { get; private set; }
    public Guid SubmittedByUserId { get; private set; }
    public string SubmittedByName { get; private set; } = "";
    public DateTimeOffset SubmittedAt { get; private set; }

    /// <summary>Simulation time the agents planned from (the workspace clock when the run started; recorded so the analysis is reproducible).</summary>
    public DateTimeOffset SimulationTime { get; private set; }
    public DateTimeOffset? StartedAt { get; private set; }
    public DateTimeOffset? CompletedAt { get; private set; }
    public string? Summary { get; private set; }
    public string? PlanJson { get; private set; }
    public string? Error { get; private set; }
    public List<AgentTask> Tasks { get; private set; } = [];

    public AgentTask AddTask(string key, AgentKind agent, string title, IReadOnlyList<string> dependsOn, int budgetMs = 5000, int maxAttempts = 2)
    {
        if (Tasks.Any(t => t.Key == key)) throw new DomainException($"Task '{key}' already exists.");
        foreach (var d in dependsOn)
            if (Tasks.All(t => t.Key != d)) throw new DomainException($"Task '{key}' depends on unknown task '{d}'.");
        var task = new AgentTask(WorkspaceId, Id, Tasks.Count + 1, key, agent, title, dependsOn, budgetMs, maxAttempts);
        Tasks.Add(task);
        return task;
    }

    /// <summary>Starts the run, fixing the simulation time the agents plan from.</summary>
    public void Start(DateTimeOffset simulationTime)
    {
        if (Status is DirectiveStatus.Completed or DirectiveStatus.Failed) throw new DomainException($"Directive {Number} has already finished.");
        Status = DirectiveStatus.Running;
        SimulationTime = simulationTime;
        StartedAt ??= DateTimeOffset.UtcNow;
    }

    public void Complete(string summary, string? planJson)
    {
        Status = DirectiveStatus.Completed;
        Summary = summary;
        PlanJson = planJson;
        CompletedAt = DateTimeOffset.UtcNow;
    }

    public void Fail(string error)
    {
        Status = DirectiveStatus.Failed;
        Error = error.Length > 500 ? error[..500] : error;
        CompletedAt = DateTimeOffset.UtcNow;
    }
}
