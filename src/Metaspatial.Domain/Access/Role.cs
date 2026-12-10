using Metaspatial.Domain.Common;

namespace Metaspatial.Domain.Access;

public static class SystemRoles
{
    public const string Viewer = "viewer";
    public const string Planner = "planner";
    public const string Procurement = "procurement";
    public const string Logistics = "logistics";
    public const string Finance = "finance";
    public const string Director = "director";
    public const string Admin = "admin";

    private static readonly string[] ReadBasics =
        [Permissions.OverviewRead, Permissions.NetworkRead, Permissions.InventoryRead, Permissions.LogisticsRead, Permissions.AgentsRead,
         Permissions.IntelligenceRead, Permissions.KnowledgeRead];

    public sealed record Template(string Key, string Name, string Description, decimal ApprovalLimit, string[] Permissions);

    /// <summary>Default role templates. ApprovalLimit is the maximum financial commitment (in workspace currency) the role may approve.</summary>
    public static readonly IReadOnlyList<Template> Templates =
    [
        new(Viewer, "Viewer", "Read-only access to dashboards, records and visualizations.", 0,
            [.. ReadBasics, Access.Permissions.ProcurementRead]),
        new(Planner, "Supply Chain Planner", "Demand planning, inventory proposals and simulations.", 0,
            [.. ReadBasics, Access.Permissions.InventoryPropose, Access.Permissions.SimulationRun, Access.Permissions.ProcurementRead,
             Access.Permissions.InventoryRecord, Access.Permissions.MasterDataManage, Access.Permissions.IntelligenceRun, Access.Permissions.KnowledgeManage]),
        new(Procurement, "Procurement Manager", "Suppliers, RFQs, quotations and purchase orders.", 1_500_000,
            [.. ReadBasics, Access.Permissions.ProcurementRead, Access.Permissions.ProcurementManage, Access.Permissions.ApprovalsDecide,
             Access.Permissions.InventoryRecord, Access.Permissions.IntelligenceRun, Access.Permissions.KnowledgeManage]),
        new(Logistics, "Logistics Manager", "Shipments, routes, dispatch and delivery exceptions.", 500_000,
            [.. ReadBasics, Access.Permissions.LogisticsManage, Access.Permissions.SimulationRun, Access.Permissions.ApprovalsDecide,
             Access.Permissions.InventoryRecord, Access.Permissions.IntelligenceRun]),
        new(Finance, "Finance Manager", "Costs, budgets, landed costs and financial approvals.", 5_000_000,
            [.. ReadBasics, Access.Permissions.FinanceRead, Access.Permissions.ProcurementRead, Access.Permissions.ApprovalsDecide]),
        new(Director, "Operations Director", "Enterprise directives, executive oversight and high-impact approvals.", 25_000_000,
            [.. ReadBasics, Access.Permissions.FinanceRead, Access.Permissions.ProcurementRead, Access.Permissions.SimulationRun,
             Access.Permissions.DirectivesSubmit, Access.Permissions.ApprovalsDecide, Access.Permissions.InventoryPropose, Access.Permissions.MembersRead,
             Access.Permissions.InventoryRecord, Access.Permissions.MasterDataManage, Access.Permissions.IntelligenceRun, Access.Permissions.KnowledgeManage]),
        new(Admin, "Workspace Administrator", "Users, roles, permissions, policies and audit.", 0,
            [Access.Permissions.OverviewRead, Access.Permissions.NetworkRead, Access.Permissions.MembersRead, Access.Permissions.MembersManage,
             Access.Permissions.RolesManage, Access.Permissions.AuditRead, Access.Permissions.WorkspaceManage,
             Access.Permissions.MasterDataManage, Access.Permissions.InventoryRead, Access.Permissions.LogisticsRead, Access.Permissions.ProcurementRead]),
    ];
}

/// <summary>A role belongs to an organization. System roles are created from templates and cannot be deleted.</summary>
public sealed class Role : Entity
{
    private Role() { }

    public Role(Guid organizationId, string key, string name, string description, decimal approvalLimit, bool isSystem)
    {
        OrganizationId = organizationId;
        Key = key;
        Name = name;
        Description = description;
        ApprovalLimit = approvalLimit;
        IsSystem = isSystem;
    }

    public Guid OrganizationId { get; private set; }
    public string Key { get; private set; } = "";
    public string Name { get; private set; } = "";
    public string Description { get; private set; } = "";
    public decimal ApprovalLimit { get; private set; }
    public bool IsSystem { get; private set; }
    public List<RolePermission> Permissions { get; private set; } = [];

    public void SetPermissions(IEnumerable<string> keys)
    {
        var distinct = keys.Distinct().ToList();
        var unknown = distinct.Where(k => !Access.Permissions.Exists(k)).ToList();
        if (unknown.Count > 0) throw new DomainException($"Unknown permissions: {string.Join(", ", unknown)}");
        Permissions.RemoveAll(p => !distinct.Contains(p.PermissionKey));
        foreach (var k in distinct.Where(k => Permissions.All(p => p.PermissionKey != k)))
            Permissions.Add(new RolePermission(Id, k));
    }

    public void SetApprovalLimit(decimal limit)
    {
        if (limit < 0) throw new DomainException("Approval limit cannot be negative.");
        ApprovalLimit = limit;
    }
}

public sealed class RolePermission
{
    private RolePermission() { }
    public RolePermission(Guid roleId, string permissionKey) { RoleId = roleId; PermissionKey = permissionKey; }
    public Guid RoleId { get; private set; }
    public string PermissionKey { get; private set; } = "";
}

public sealed class PermissionRecord
{
    private PermissionRecord() { }
    public PermissionRecord(string key, string module, string description) { Key = key; Module = module; Description = description; }
    public string Key { get; private set; } = "";
    public string Module { get; private set; } = "";
    public string Description { get; private set; } = "";
}

/// <summary>A user's role assignment inside one workspace.</summary>
public sealed class WorkspaceMember : Entity, IWorkspaceScoped
{
    private WorkspaceMember() { }

    public WorkspaceMember(Guid workspaceId, Guid userId, Guid roleId)
    {
        WorkspaceId = workspaceId;
        UserId = userId;
        RoleId = roleId;
        JoinedAt = DateTimeOffset.UtcNow;
    }

    public Guid WorkspaceId { get; private set; }
    public Guid UserId { get; private set; }
    public Guid RoleId { get; private set; }
    public Role? Role { get; private set; }
    public DateTimeOffset JoinedAt { get; private set; }

    /// <summary>
    /// Set when an administrator-issued password reset is used. Until then the member cannot approve or commit spend, so
    /// whoever holds a reset link cannot take over someone's approval authority before the real owner notices they are locked out.
    /// </summary>
    public DateTimeOffset? ApprovalsPausedUntil { get; private set; }

    public static readonly TimeSpan ResetCoolingOff = TimeSpan.FromHours(24);

    public void AssignRole(Guid roleId) => RoleId = roleId;

    public void PauseApprovalsAfterReset(DateTimeOffset now) => ApprovalsPausedUntil = now + ResetCoolingOff;

    public bool ApprovalsPaused(DateTimeOffset now) => ApprovalsPausedUntil is { } until && until > now;
}
