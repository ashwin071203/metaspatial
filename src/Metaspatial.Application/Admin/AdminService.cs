using FluentValidation;
using Metaspatial.Application.Abstractions;
using Metaspatial.Application.Access;
using Metaspatial.Contracts;
using Metaspatial.Contracts.Admin;
using Metaspatial.Domain.Access;
using Metaspatial.Domain.Audit;
using Microsoft.EntityFrameworkCore;

namespace Metaspatial.Application.Admin;

public sealed class AdminService(IAppDbContext db, ITenantContext tenant, IUserDirectory users, IAuditLog audit)
{
    public async Task<IReadOnlyList<MemberDto>> ListMembersAsync(CancellationToken ct)
    {
        var members = await db.WorkspaceMembers.AsNoTracking().Include(m => m.Role).OrderBy(m => m.JoinedAt).ToListAsync(ct);
        var directory = await users.GetAsync(members.Select(m => m.UserId), ct);
        return members.Select(m =>
        {
            var u = directory.GetValueOrDefault(m.UserId);
            return new MemberDto(m.Id, m.UserId, u?.DisplayName ?? "Unknown user", u?.Email ?? "", m.RoleId, m.Role!.Key, m.Role.Name, m.JoinedAt);
        }).OrderBy(m => m.DisplayName).ToList();
    }

    public async Task<IReadOnlyList<RoleDto>> ListRolesAsync(CancellationToken ct)
    {
        var orgId = tenant.OrganizationId!.Value;
        var counts = await db.WorkspaceMembers.GroupBy(m => m.RoleId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        var roles = await db.Roles.AsNoTracking().Include(r => r.Permissions).Where(r => r.OrganizationId == orgId).ToListAsync(ct);
        var order = SystemRoles.Templates.Select(t => t.Key).ToList();
        return roles
            .OrderBy(r => order.IndexOf(r.Key) is var i && i < 0 ? int.MaxValue : i).ThenBy(r => r.Name)
            .Select(r => new RoleDto(r.Id, r.Key, r.Name, r.Description, r.IsSystem, r.ApprovalLimit,
                r.Permissions.Select(p => p.PermissionKey).Order().ToList(), counts.GetValueOrDefault(r.Id)))
            .ToList();
    }

    public static IReadOnlyList<PermissionDto> ListPermissions() =>
        Permissions.All.Select(p => new PermissionDto(p.Key, p.Module, p.Description)).ToList();

    public async Task<MemberDto> AssignRoleAsync(Guid memberId, AssignRoleRequest request, CancellationToken ct)
    {
        var member = await db.WorkspaceMembers.Include(m => m.Role).SingleOrDefaultAsync(m => m.Id == memberId, ct)
            ?? throw new NotFoundException("Member not found.");
        var role = await db.Roles.SingleOrDefaultAsync(r => r.Id == request.RoleId && r.OrganizationId == tenant.OrganizationId, ct)
            ?? throw new NotFoundException("Role not found.");

        if (member.UserId == tenant.UserId)
            throw new ForbiddenException("You cannot change your own role. Ask another administrator.");

        if (member.Role!.Key == SystemRoles.Admin && role.Key != SystemRoles.Admin)
        {
            var admins = await db.WorkspaceMembers.CountAsync(m => m.Role!.Key == SystemRoles.Admin, ct);
            if (admins <= 1) throw new ConflictException("A workspace must keep at least one administrator.");
        }

        var before = new { role = member.Role.Key };
        member.AssignRole(role.Id);
        audit.Record("member.role.assign", "WorkspaceMember", member.Id.ToString(), AuditOutcome.Success, before, new { role = role.Key });
        await db.SaveChangesAsync(ct);

        return (await ListMembersAsync(ct)).Single(m => m.MemberId == memberId);
    }

    public async Task<RoleDto> UpdateRoleAsync(Guid roleId, UpdateRoleRequest request, CancellationToken ct)
    {
        await new UpdateRoleValidator().ValidateAndThrowAsync(request, ct);
        var role = await db.Roles.Include(r => r.Permissions)
            .SingleOrDefaultAsync(r => r.Id == roleId && r.OrganizationId == tenant.OrganizationId, ct)
            ?? throw new NotFoundException("Role not found.");

        if (role.Key == SystemRoles.Admin)
            throw new ForbiddenException("The Workspace Administrator role is protected to prevent lock-out.");

        var before = new { permissions = role.Permissions.Select(p => p.PermissionKey).Order().ToList(), role.ApprovalLimit };
        role.SetPermissions(request.Permissions);
        role.SetApprovalLimit(request.ApprovalLimit);
        audit.Record("role.update", "Role", role.Id.ToString(), AuditOutcome.Success, before,
            new { permissions = request.Permissions.Order().ToList(), request.ApprovalLimit });
        await db.SaveChangesAsync(ct);

        return (await ListRolesAsync(ct)).Single(r => r.Id == roleId);
    }

    public async Task<PagedResult<AuditEventDto>> ListAuditAsync(AuditQuery query, CancellationToken ct)
    {
        var wsId = tenant.RequireWorkspace();
        var q = db.AuditEvents.AsNoTracking().Where(a => a.WorkspaceId == wsId);
        if (Enum.TryParse<AuditOutcome>(query.Outcome, true, out var outcome)) q = q.Where(a => a.Outcome == outcome);
        if (!string.IsNullOrWhiteSpace(query.Action)) q = q.Where(a => a.Action.StartsWith(query.Action));

        var page = new PageQuery(query.Page, query.PageSize);
        var total = await q.CountAsync(ct);
        var items = await q.OrderByDescending(a => a.OccurredAt).Skip((page.SafePage - 1) * page.SafePageSize).Take(page.SafePageSize)
            .Select(a => new AuditEventDto(a.Id, a.OccurredAt, a.ActorName, a.ActorUserId, a.Action, a.ResourceType, a.ResourceId,
                a.Outcome.ToString(), a.Before, a.After, a.Detail))
            .ToListAsync(ct);
        return new PagedResult<AuditEventDto>(items, page.SafePage, page.SafePageSize, total);
    }
}

public sealed class UpdateRoleValidator : AbstractValidator<UpdateRoleRequest>
{
    public UpdateRoleValidator()
    {
        RuleFor(x => x.Permissions).NotNull();
        RuleForEach(x => x.Permissions).Must(Permissions.Exists).WithMessage("Unknown permission '{PropertyValue}'.");
        RuleFor(x => x.ApprovalLimit).InclusiveBetween(0, 1_000_000_000);
    }
}
