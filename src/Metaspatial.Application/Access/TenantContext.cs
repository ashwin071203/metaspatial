namespace Metaspatial.Application.Access;

public interface ITenantContext
{
    Guid? UserId { get; }
    string ActorName { get; }
    Guid? OrganizationId { get; }
    Guid? WorkspaceId { get; }
    string? RoleKey { get; }
    decimal ApprovalLimit { get; }
    IReadOnlySet<string> Permissions { get; }
    string? CorrelationId { get; }
    bool HasPermission(string permission);
    Guid RequireWorkspace();
}

/// <summary>Request-scoped identity and tenant information, populated by the API after the membership check.</summary>
public sealed class TenantContext : ITenantContext
{
    public Guid? UserId { get; private set; }
    public string ActorName { get; private set; } = "anonymous";
    public Guid? OrganizationId { get; private set; }
    public Guid? WorkspaceId { get; private set; }
    public string? RoleKey { get; private set; }
    public decimal ApprovalLimit { get; private set; }
    public IReadOnlySet<string> Permissions { get; private set; } = new HashSet<string>();
    public string? CorrelationId { get; set; }

    public bool HasPermission(string permission) => Permissions.Contains(permission);

    public Guid RequireWorkspace() => WorkspaceId ?? throw new InvalidOperationException("No workspace in context.");

    public void SetUser(Guid userId, string actorName)
    {
        UserId = userId;
        ActorName = actorName;
    }

    /// <summary>For background processes acting on a workspace as the platform itself (no user, no permissions).</summary>
    public void SetSystemWorkspace(Guid workspaceId, string actorName)
    {
        WorkspaceId = workspaceId;
        ActorName = actorName;
    }

    public void SetWorkspace(WorkspaceAccess access)
    {
        OrganizationId = access.OrganizationId;
        WorkspaceId = access.WorkspaceId;
        RoleKey = access.RoleKey;
        ApprovalLimit = access.ApprovalLimit;
        Permissions = access.Permissions;
    }
}

public sealed record WorkspaceAccess(Guid WorkspaceId, string WorkspaceName, Guid OrganizationId, string OrganizationName, string Currency,
    DateTimeOffset SimulationTime, bool IsSimulated, Guid RoleId, string RoleKey, string RoleName, decimal ApprovalLimit, IReadOnlySet<string> Permissions,
    DateTimeOffset? ApprovalsPausedUntil = null, bool SharedDemo = false);
