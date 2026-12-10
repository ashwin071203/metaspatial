using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Metaspatial.Application.Abstractions;
using Metaspatial.Application.Access;
using Metaspatial.Contracts.Admin;
using Metaspatial.Contracts.Auth;
using Metaspatial.Domain.Access;
using Metaspatial.Domain.Audit;
using Metaspatial.Domain.Common;
using Metaspatial.Domain.Tenancy;
using Metaspatial.Infrastructure.Persistence;
using Metaspatial.Infrastructure.Seeding;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace Metaspatial.Infrastructure.Identity;

/// <summary>
/// The one-time code that must accompany first-run setup, so that whoever reaches an empty installation first cannot claim
/// it. Taken from <c>Setup:Code</c> when configured; otherwise generated at start-up and written to the server log.
/// </summary>
public sealed class SetupCode(IConfiguration config)
{
    public string Value { get; } = string.IsNullOrWhiteSpace(config["Setup:Code"]) ? Generate() : config["Setup:Code"]!.Trim();
    public bool IsConfigured { get; } = !string.IsNullOrWhiteSpace(config["Setup:Code"]);

    /// <summary>On by default. Local development turns it off (appsettings.Development.json); Production refuses to start without it.</summary>
    public bool Required { get; } = config.GetValue("Setup:RequireCode", true);

    /// <summary>Whether a request must present the code. Turning the code off only waives it for requests from this machine.</summary>
    public bool RequiredFor(bool isLocalRequest) => Required || !isLocalRequest;

    public bool Matches(string? candidate, bool isLocalRequest)
    {
        if (!RequiredFor(isLocalRequest)) return true;
        var a = Encoding.UTF8.GetBytes(Normalize(candidate ?? ""));
        var b = Encoding.UTF8.GetBytes(Normalize(Value));
        return CryptographicOperations.FixedTimeEquals(a, b);
    }

    private static string Normalize(string s) => s.Trim().Replace("-", "").ToUpperInvariant();

    private static string Generate()
    {
        const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"; // no 0/O or 1/I
        var chars = Enumerable.Range(0, 12).Select(_ => alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)]).ToArray();
        return $"{new string(chars, 0, 4)}-{new string(chars, 4, 4)}-{new string(chars, 8, 4)}";
    }
}

/// <summary>Accounts on a production installation: first-run setup, invitations, password resets and membership removal.</summary>
public sealed class AccountService(AppDbContext db, UserManager<AppUser> users, SetupCode setupCode, IConfiguration config, ITenantContext tenant,
    IAuditLog audit, DemoShowcase showcase)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    // ── System status and first-run setup ──────────────────────────────────────────────────────────────

    public async Task<SystemStatusDto> StatusAsync(bool isLocalRequest, CancellationToken ct)
    {
        var setupRequired = !await db.Organizations.AnyAsync(ct);
        var demo = config.GetValue("Seed:Demo", false) && await db.Organizations.AnyAsync(o => o.Slug == DemoShowcase.OrganizationSlug, ct);
        var accounts = demo
            ? DatabaseSeeder.SouthernUsers.Select(u => new DemoAccountDto(SystemRoles.Templates.Single(t => t.Key == u.RoleKey).Name, u.Email, u.RoleKey, u.DisplayName)).ToList()
            : [];
        return new SystemStatusDto(setupRequired, demo, accounts, setupCode.RequiredFor(isLocalRequest), demo && showcase.OneClick);
    }

    /// <summary>
    /// One-click sign-in to the fictional demo company (showcase mode). Only the seeded demo accounts qualify, and only while every
    /// membership they hold is in the demo company, so this can never open a real account.
    /// </summary>
    public async Task<AppUser> DemoSignInAsync(string? email, string? correlationId, CancellationToken ct)
    {
        if (!showcase.OneClick || !config.GetValue("Seed:Demo", false)) throw new NotFoundException("One-click demo access is not enabled on this server.");
        var seed = DatabaseSeeder.SouthernUsers.SingleOrDefault(u => string.Equals(u.Email, email?.Trim(), StringComparison.OrdinalIgnoreCase))
                   ?? throw new NotFoundException("That is not a demo account.");
        var user = await users.FindByEmailAsync(seed.Email) ?? throw new NotFoundException("The demo company has not been set up on this server.");
        if (!await IsDemoOnlyAsync(user.Id, ct)) throw new ForbiddenException("This account is not limited to the demo company.");
        db.AuditEvents.Add(new AuditEvent(null, null, user.Id, user.DisplayName, "auth.login.demo", "User", user.Id.ToString(),
            AuditOutcome.Success, null, null, null, correlationId));
        await db.SaveChangesAsync(ct);
        return user;
    }

    /// <summary>True when the user belongs to the demo company and nothing else.</summary>
    private async Task<bool> IsDemoOnlyAsync(Guid userId, CancellationToken ct)
    {
        var slugs = await db.WorkspaceMembers.IgnoreQueryFilters().Where(m => m.UserId == userId)
            .Join(db.Workspaces.IgnoreQueryFilters(), m => m.WorkspaceId, w => w.Id, (m, w) => w.Organization!.Slug).Distinct().ToListAsync(ct);
        return slugs.Count > 0 && slugs.All(s => s == DemoShowcase.OrganizationSlug);
    }

    /// <summary>
    /// Creates the organization, its first (live) workspace, the system roles and the first administrator. Allowed only while
    /// no organization exists; a database advisory lock makes two simultaneous attempts safe.
    /// </summary>
    public async Task<AppUser> SetupAsync(SetupRequest r, bool isLocalRequest, string? correlationId, CancellationToken ct)
    {
        if (!setupCode.Matches(r.SetupCode, isLocalRequest)) throw new ForbiddenException("The setup code is not correct. It is printed in the server log at start-up.");
        var orgName = Required(r.OrganizationName, "Organization name", 160);
        // Optional: most companies start with one network and can rename it later.
        var wsName = string.IsNullOrWhiteSpace(r.WorkspaceName) ? "Main network" : Required(r.WorkspaceName, "Workspace name", 160);
        var adminName = Required(r.AdminName, "Your name", 120);
        var email = UserInvitation.NormalizeEmail(r.AdminEmail);
        if (email.Length is < 3 or > 256 || !email.Contains('@')) throw new DomainException("Enter a valid email address.");

        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(7270001)", ct);
            if (await db.Organizations.AnyAsync(ct)) throw new ConflictException("This installation has already been set up. Sign in instead.");

            var org = new Organization(orgName, Slugify(orgName));
            db.Organizations.Add(org);
            var ws = new Workspace(org.Id, wsName, Slugify(wsName), DateTimeOffset.UtcNow);
            db.Workspaces.Add(ws);
            var roles = CreateSystemRoles(org.Id);
            await db.SaveChangesAsync(ct);

            var user = new AppUser { UserName = email, Email = email, EmailConfirmed = true, DisplayName = adminName };
            ThrowIfFailed(await users.CreateAsync(user, r.AdminPassword ?? ""));
            db.WorkspaceMembers.Add(new WorkspaceMember(ws.Id, user.Id, roles[SystemRoles.Admin].Id));
            db.AuditEvents.Add(new AuditEvent(org.Id, ws.Id, user.Id, user.DisplayName, "setup.complete", "Organization", org.Id.ToString(),
                AuditOutcome.Success, null, Serialize(new { organization = org.Name, workspace = ws.Name, admin = email }), null, correlationId));
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return user;
        });
    }

    private Dictionary<string, Role> CreateSystemRoles(Guid organizationId)
    {
        var roles = new Dictionary<string, Role>();
        foreach (var t in SystemRoles.Templates)
        {
            var role = new Role(organizationId, t.Key, t.Name, t.Description, t.ApprovalLimit, isSystem: true);
            role.SetPermissions(t.Permissions);
            db.Set<Role>().Add(role);
            roles[t.Key] = role;
        }
        return roles;
    }

    // ── Invitations (administrators) ───────────────────────────────────────────────────────────────────

    public async Task<IReadOnlyList<InvitationDto>> ListInvitationsAsync(CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var rows = await db.UserInvitations.AsNoTracking().Include(i => i.Role)
            .Where(i => i.AcceptedAt == null && (i.RevokedAt == null || i.RevokedAt > now.AddDays(-7)))
            .OrderByDescending(i => i.CreatedAt).Take(200).ToListAsync(ct);
        var inviters = await InviterNamesAsync(rows.Select(r => r.InvitedByUserId), ct);
        return rows.Select(i => ToDto(i, inviters, now)).ToList();
    }

    public async Task<InvitationLinkDto> InviteAsync(InviteMemberRequest r, CancellationToken ct)
    {
        var wsId = tenant.RequireWorkspace();
        var actor = tenant.UserId ?? throw new ForbiddenException("A signed-in user is required.");
        var role = await db.Set<Role>().SingleOrDefaultAsync(x => x.Id == r.RoleId && x.OrganizationId == tenant.OrganizationId, ct)
                   ?? throw new NotFoundException("Role not found.");
        var email = UserInvitation.NormalizeEmail(r.Email);

        var existing = await users.FindByEmailAsync(email);
        if (existing is not null && await db.WorkspaceMembers.AnyAsync(m => m.UserId == existing.Id, ct))
            throw new ConflictException($"{email} is already a member of this workspace.");
        var now = DateTimeOffset.UtcNow;
        var pending = await db.UserInvitations.Where(i => i.Email == email && i.AcceptedAt == null && i.RevokedAt == null).ToListAsync(ct);
        if (pending.Any(i => i.IsPending(now)))
            throw new ConflictException($"{email} already has a pending invitation. Renew it to get a new link.");

        var (invitation, token) = UserInvitation.Create(wsId, email, r.DisplayName, role.Id, actor, now);
        db.UserInvitations.Add(invitation);
        audit.Record("member.invite", "Invitation", invitation.Id.ToString(), AuditOutcome.Success,
            after: new { email, name = invitation.DisplayName, role = role.Key });
        await db.SaveChangesAsync(ct);

        var dto = ToDto(invitation, new Dictionary<Guid, string> { [actor] = tenant.ActorName }, now) with { RoleName = role.Name };
        return new InvitationLinkDto(dto, InvitePath(token));
    }

    public async Task<InvitationLinkDto> RenewInvitationAsync(Guid id, CancellationToken ct)
    {
        var invitation = await db.UserInvitations.Include(i => i.Role).SingleOrDefaultAsync(i => i.Id == id, ct)
                         ?? throw new NotFoundException("Invitation not found.");
        var now = DateTimeOffset.UtcNow;
        var token = invitation.Renew(now);
        audit.Record("member.invite.renew", "Invitation", invitation.Id.ToString(), AuditOutcome.Success, after: new { invitation.Email });
        await db.SaveChangesAsync(ct);
        var inviters = await InviterNamesAsync([invitation.InvitedByUserId], ct);
        return new InvitationLinkDto(ToDto(invitation, inviters, now), InvitePath(token));
    }

    public async Task RevokeInvitationAsync(Guid id, CancellationToken ct)
    {
        var invitation = await db.UserInvitations.SingleOrDefaultAsync(i => i.Id == id, ct) ?? throw new NotFoundException("Invitation not found.");
        invitation.Revoke(DateTimeOffset.UtcNow);
        audit.Record("member.invite.revoke", "Invitation", invitation.Id.ToString(), AuditOutcome.Success, after: new { invitation.Email });
        await db.SaveChangesAsync(ct);
    }

    // ── Invitations (the invited person; anonymous, so tenant filters are bypassed explicitly) ─────────

    public async Task<InvitationPreviewDto> PreviewInvitationAsync(string token, CancellationToken ct)
    {
        var (invitation, ws) = await FindPendingAsync(token, ct);
        var exists = await users.FindByEmailAsync(invitation.Email) is not null;
        return new InvitationPreviewDto(invitation.Email, invitation.DisplayName, ws.Name, ws.Organization!.Name, invitation.Role!.Name, exists,
            invitation.ExpiresAt);
    }

    /// <summary>
    /// Accepts an invitation. A new person sets their password; someone who already has an account confirms it with their
    /// existing password. Either way they become a member with the invited role.
    /// </summary>
    public async Task<AppUser> AcceptInvitationAsync(AcceptInvitationRequest r, string? correlationId, CancellationToken ct)
    {
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var (invitation, ws) = await FindPendingAsync(r.Token, ct);
            var user = await users.FindByEmailAsync(invitation.Email);
            if (user is null)
            {
                user = new AppUser { UserName = invitation.Email, Email = invitation.Email, EmailConfirmed = true, DisplayName = invitation.DisplayName };
                ThrowIfFailed(await users.CreateAsync(user, r.Password ?? ""));
            }
            else
            {
                if (await users.IsLockedOutAsync(user))
                    throw new ForbiddenException("This account is temporarily locked after repeated failed attempts. Try again later.");
                if (!await users.CheckPasswordAsync(user, r.Password ?? ""))
                {
                    await users.AccessFailedAsync(user);
                    throw new DomainException("That is not the password for this account.");
                }
                await users.ResetAccessFailedCountAsync(user);
            }

            if (!await db.WorkspaceMembers.IgnoreQueryFilters().AnyAsync(m => m.WorkspaceId == ws.Id && m.UserId == user.Id, ct))
                db.WorkspaceMembers.Add(new WorkspaceMember(ws.Id, user.Id, invitation.RoleId));
            invitation.Accept(DateTimeOffset.UtcNow);
            db.AuditEvents.Add(new AuditEvent(ws.OrganizationId, ws.Id, user.Id, user.DisplayName, "member.invite.accept", "Invitation",
                invitation.Id.ToString(), AuditOutcome.Success, null, Serialize(new { invitation.Email, role = invitation.Role!.Key }), null, correlationId));
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return user;
        });
    }

    private async Task<(UserInvitation Invitation, Workspace Workspace)> FindPendingAsync(string token, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 100) throw new NotFoundException("This invitation link is not valid.");
        var hash = UserInvitation.Hash(token.Trim());
        var invitation = await db.UserInvitations.IgnoreQueryFilters().Include(i => i.Role).SingleOrDefaultAsync(i => i.TokenHash == hash, ct);
        if (invitation is null || !invitation.IsPending(DateTimeOffset.UtcNow))
            throw new NotFoundException("This invitation link is not valid any more. It may have expired, been used or been withdrawn; ask an administrator for a new one.");
        var ws = await db.Workspaces.Include(w => w.Organization).SingleAsync(w => w.Id == invitation.WorkspaceId, ct);
        return (invitation, ws);
    }

    // ── Members and passwords ──────────────────────────────────────────────────────────────────────────

    public async Task RemoveMemberAsync(Guid memberId, CancellationToken ct)
    {
        var member = await db.WorkspaceMembers.Include(m => m.Role).SingleOrDefaultAsync(m => m.Id == memberId, ct)
                     ?? throw new NotFoundException("Member not found.");
        if (member.UserId == tenant.UserId) throw new ForbiddenException("You cannot remove yourself. Ask another administrator.");
        if (member.Role!.Key == SystemRoles.Admin && await db.WorkspaceMembers.CountAsync(m => m.Role!.Key == SystemRoles.Admin, ct) <= 1)
            throw new ConflictException("A workspace must keep at least one administrator.");
        var user = await users.FindByIdAsync(member.UserId.ToString());
        db.WorkspaceMembers.Remove(member);
        audit.Record("member.remove", "WorkspaceMember", member.Id.ToString(), AuditOutcome.Success,
            before: new { email = user?.Email, role = member.Role.Key });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// A one-time password reset link for a member, for installations without email. Only for people whose memberships are all
    /// inside the administrator's organization, so one organization's admin can never take over another's account.
    /// </summary>
    public async Task<PasswordResetLinkDto> CreateResetLinkAsync(Guid memberId, CancellationToken ct)
    {
        var member = await db.WorkspaceMembers.SingleOrDefaultAsync(m => m.Id == memberId, ct) ?? throw new NotFoundException("Member not found.");
        var orgs = await db.WorkspaceMembers.IgnoreQueryFilters().Where(m => m.UserId == member.UserId)
            .Join(db.Workspaces, m => m.WorkspaceId, w => w.Id, (m, w) => w.OrganizationId).Distinct().ToListAsync(ct);
        if (orgs.Any(o => o != tenant.OrganizationId))
            throw new ForbiddenException("This person also belongs to another organization; they must reset their password there or change it themselves.");
        var user = await users.FindByIdAsync(member.UserId.ToString()) ?? throw new NotFoundException("User not found.");
        var token = await users.GeneratePasswordResetTokenAsync(user);
        audit.Record("member.password.reset-link", "User", user.Id.ToString(), AuditOutcome.Success, after: new { user.Email });
        await db.SaveChangesAsync(ct);
        return new PasswordResetLinkDto($"/reset-password?user={user.Id}&token={Uri.EscapeDataString(token)}", DateTimeOffset.UtcNow.AddDays(1));
    }

    public async Task<AppUser> ResetPasswordAsync(ResetPasswordRequest r, string? correlationId, CancellationToken ct)
    {
        var user = await users.FindByIdAsync(r.UserId.ToString());
        var result = user is null ? null : await users.ResetPasswordAsync(user, r.Token ?? "", r.NewPassword ?? "");
        if (user is null || result is null || result.Errors.Any(e => e.Code == "InvalidToken"))
            throw new DomainException("This reset link is not valid any more. Ask an administrator for a new one.");
        ThrowIfFailed(result);
        await users.ResetAccessFailedCountAsync(user);
        await users.SetLockoutEndDateAsync(user, null);
        // Reset links are issued by administrators (there is no email), so whoever used this one may not be the account's owner.
        // Withhold spending authority for a cooling-off period; the owner, now locked out, has time to notice and report it.
        var now = DateTimeOffset.UtcNow;
        foreach (var m in await db.WorkspaceMembers.IgnoreQueryFilters().Where(m => m.UserId == user.Id).ToListAsync(ct))
            m.PauseApprovalsAfterReset(now);
        db.AuditEvents.Add(new AuditEvent(null, null, user.Id, user.DisplayName, "auth.password.reset", "User", user.Id.ToString(),
            AuditOutcome.Success, null, null, null, correlationId));
        await db.SaveChangesAsync(ct);
        return user;
    }

    public async Task<AppUser> ChangePasswordAsync(Guid userId, ChangePasswordRequest r, string? correlationId, CancellationToken ct)
    {
        var user = await users.FindByIdAsync(userId.ToString()) ?? throw new NotFoundException("User not found.");
        if (showcase.OneClick && await IsDemoOnlyAsync(user.Id, ct))
            throw new ForbiddenException("This is a shared demo account, so its password can't be changed.");
        var result = await users.ChangePasswordAsync(user, r.CurrentPassword ?? "", r.NewPassword ?? "");
        if (result.Errors.Any(e => e.Code == "PasswordMismatch")) throw new DomainException("Your current password is not correct.");
        ThrowIfFailed(result);
        db.AuditEvents.Add(new AuditEvent(null, null, user.Id, user.DisplayName, "auth.password.change", "User", user.Id.ToString(),
            AuditOutcome.Success, null, null, null, correlationId));
        await db.SaveChangesAsync(ct);
        return user;
    }

    // ── Helpers ────────────────────────────────────────────────────────────────────────────────────────

    private async Task<Dictionary<Guid, string>> InviterNamesAsync(IEnumerable<Guid> ids, CancellationToken ct)
    {
        var list = ids.Distinct().ToList();
        return await db.Users.Where(u => list.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);
    }

    private static InvitationDto ToDto(UserInvitation i, IReadOnlyDictionary<Guid, string> inviters, DateTimeOffset now) =>
        new(i.Id, i.Email, i.DisplayName, i.RoleId, i.Role?.Name ?? "", i.Status(now), i.CreatedAt, i.ExpiresAt,
            inviters.GetValueOrDefault(i.InvitedByUserId) ?? "Unknown");

    private static string InvitePath(string token) => $"/invite/{token}";

    private static string Required(string? value, string label, int max)
    {
        var v = (value ?? "").Trim();
        if (v.Length == 0) throw new DomainException($"{label} is required.");
        if (v.Length > max) throw new DomainException($"{label} must be at most {max} characters.");
        return v;
    }

    private static string Slugify(string name)
    {
        var slug = Regex.Replace(name.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
        if (slug.Length > 60) slug = slug[..60].TrimEnd('-');
        return slug.Length == 0 ? "org" : slug;
    }

    private static void ThrowIfFailed(IdentityResult result)
    {
        if (!result.Succeeded) throw new DomainException(string.Join(" ", result.Errors.Select(e => e.Description)));
    }

    private static string Serialize(object o) => JsonSerializer.Serialize(o, Json);
}
