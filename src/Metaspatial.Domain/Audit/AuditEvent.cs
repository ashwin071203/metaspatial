using Metaspatial.Domain.Common;

namespace Metaspatial.Domain.Audit;

public enum AuditOutcome { Success, Denied, Failed }

/// <summary>Immutable record of a security-relevant or business action.</summary>
public sealed class AuditEvent : Entity
{
    private AuditEvent() { }

    public AuditEvent(Guid? organizationId, Guid? workspaceId, Guid? actorUserId, string actorName, string action,
        string resourceType, string? resourceId, AuditOutcome outcome, string? before, string? after, string? detail, string? correlationId)
    {
        OrganizationId = organizationId;
        WorkspaceId = workspaceId;
        ActorUserId = actorUserId;
        ActorName = actorName;
        Action = action;
        ResourceType = resourceType;
        ResourceId = resourceId;
        Outcome = outcome;
        Before = before;
        After = after;
        Detail = detail;
        CorrelationId = correlationId;
        OccurredAt = DateTimeOffset.UtcNow;
    }

    public Guid? OrganizationId { get; private set; }
    public Guid? WorkspaceId { get; private set; }
    public Guid? ActorUserId { get; private set; }
    public string ActorName { get; private set; } = "";
    public string Action { get; private set; } = "";
    public string ResourceType { get; private set; } = "";
    public string? ResourceId { get; private set; }
    public AuditOutcome Outcome { get; private set; }
    public string? Before { get; private set; }
    public string? After { get; private set; }
    public string? Detail { get; private set; }
    public string? CorrelationId { get; private set; }
    public DateTimeOffset OccurredAt { get; private set; }
}
