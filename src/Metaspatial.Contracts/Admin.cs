namespace Metaspatial.Contracts.Admin;

public sealed record MemberDto(Guid MemberId, Guid UserId, string DisplayName, string Email, Guid RoleId, string RoleKey, string RoleName,
    DateTimeOffset JoinedAt);

public sealed record RoleDto(Guid Id, string Key, string Name, string Description, bool IsSystem, decimal ApprovalLimit,
    IReadOnlyList<string> Permissions, int MemberCount);

public sealed record PermissionDto(string Key, string Module, string Description);

public sealed record AssignRoleRequest(Guid RoleId);

public sealed record UpdateRoleRequest(IReadOnlyList<string> Permissions, decimal ApprovalLimit);

public sealed record AuditEventDto(Guid Id, DateTimeOffset OccurredAt, string ActorName, Guid? ActorUserId, string Action,
    string ResourceType, string? ResourceId, string Outcome, string? Before, string? After, string? Detail);

public sealed record AuditQuery(string? Outcome = null, string? Action = null, int Page = 1, int PageSize = 50);

public sealed record InviteMemberRequest(string Email, string DisplayName, Guid RoleId);

public sealed record InvitationDto(Guid Id, string Email, string DisplayName, Guid RoleId, string RoleName, string Status,
    DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt, string InvitedBy);

/// <summary>LinkPath is shown to the administrator once (only a hash of its token is stored); they share it with the person.</summary>
public sealed record InvitationLinkDto(InvitationDto Invitation, string LinkPath);

/// <summary>A one-time password reset link for a member, for installations without email delivery.</summary>
public sealed record PasswordResetLinkDto(string LinkPath, DateTimeOffset ExpiresAt);
