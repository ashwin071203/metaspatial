using Metaspatial.Application.Abstractions;
using Metaspatial.Contracts.Auth;
using Metaspatial.Domain.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace Metaspatial.Application.Access;

/// <summary>Resolves what a user may do in a workspace. This is the source of truth for backend authorization.</summary>
public sealed class AccessService(IAppDbContext db, DemoShowcase demo)
{
    public async Task<WorkspaceAccess?> ResolveAsync(Guid userId, Guid workspaceId, CancellationToken ct)
    {
        var row = await db.WorkspaceMembers.IgnoreQueryFilters().AsNoTracking()
            .Where(m => m.UserId == userId && m.WorkspaceId == workspaceId)
            .Join(db.Workspaces, m => m.WorkspaceId, w => w.Id, (m, w) => new { m, w })
            .Select(x => new
            {
                x.w.Id, x.w.Name, x.w.OrganizationId, OrgName = x.w.Organization!.Name, x.w.Currency, x.w.SimulationTime, x.w.Mode,
                x.m.RoleId, RoleKey = x.m.Role!.Key, RoleName = x.m.Role.Name, x.m.Role.ApprovalLimit,
                RoleOrg = x.m.Role.OrganizationId,
                Perms = x.m.Role.Permissions.Select(p => p.PermissionKey).ToList(),
                x.m.ApprovalsPausedUntil,
                OrgSlug = x.w.Organization!.Slug,
            })
            .SingleOrDefaultAsync(ct);

        // Defense in depth: a role from another organization never grants access.
        if (row is null || row.RoleOrg != row.OrganizationId) return null;

        // After an administrator-issued password reset, spending authority is withheld for a cooling-off period. Every limit
        // check and the approvals permission read from here, so this one place covers approvals, awards and purchase orders.
        var paused = row.ApprovalsPausedUntil is { } until && until > DateTimeOffset.UtcNow;
        var perms = row.Perms.ToHashSet();
        if (paused) perms.Remove(Domain.Access.Permissions.ApprovalsDecide);
        // The public demo company is shared by every visitor: nothing that would break it for the next one.
        var sharedDemo = demo.IsSharedDemo(row.OrgSlug);
        if (sharedDemo) perms.ExceptWith(DemoShowcase.Withheld);

        return new WorkspaceAccess(row.Id, row.Name, row.OrganizationId, row.OrgName, row.Currency,
            row.Mode == WorkspaceMode.Live ? DateTimeOffset.UtcNow : row.SimulationTime, row.Mode == WorkspaceMode.Simulated, row.RoleId, row.RoleKey,
            row.RoleName, paused ? 0 : row.ApprovalLimit, perms, paused ? row.ApprovalsPausedUntil : null, sharedDemo);
    }

    public async Task<IReadOnlyList<MembershipDto>> GetMembershipsAsync(Guid userId, CancellationToken ct) =>
        await db.WorkspaceMembers.IgnoreQueryFilters().AsNoTracking()
            .Where(m => m.UserId == userId)
            .Join(db.Workspaces, m => m.WorkspaceId, w => w.Id, (m, w) => new { m, w })
            .OrderBy(x => x.w.Organization!.Name).ThenBy(x => x.w.Name)
            .Select(x => new MembershipDto(x.w.Id, x.w.Name, x.w.OrganizationId, x.w.Organization!.Name, x.m.Role!.Key, x.m.Role.Name))
            .ToListAsync(ct);

    public static WorkspaceContextDto ToDto(WorkspaceAccess a) =>
        new(a.WorkspaceId, a.WorkspaceName, a.OrganizationId, a.OrganizationName, a.Currency, a.SimulationTime, a.IsSimulated,
            a.RoleKey, a.RoleName, a.ApprovalLimit, a.Permissions.Order().ToList(), a.ApprovalsPausedUntil, a.SharedDemo);
}
