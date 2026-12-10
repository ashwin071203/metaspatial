namespace Metaspatial.Contracts.Auth;

public sealed record LoginRequest(string Email, string Password);

public sealed record MembershipDto(Guid WorkspaceId, string WorkspaceName, Guid OrganizationId, string OrganizationName,
    string RoleKey, string RoleName);

public sealed record MeResponse(Guid UserId, string Email, string DisplayName, IReadOnlyList<MembershipDto> Memberships);

public sealed record WorkspaceContextDto(Guid WorkspaceId, string WorkspaceName, Guid OrganizationId, string OrganizationName,
    string Currency, DateTimeOffset SimulationTime, bool IsSimulated, string RoleKey, string RoleName, decimal ApprovalLimit,
    IReadOnlyList<string> Permissions, DateTimeOffset? ApprovalsPausedUntil = null, bool SharedDemo = false);

// ── First-run setup and system status ───────────────────────────────────────────────────────────────────

/// <summary>DemoAccounts is empty unless the opt-in demo companies are seeded on this server.</summary>
public sealed record SystemStatusDto(bool SetupRequired, bool DemoEnabled, IReadOnlyList<DemoAccountDto> DemoAccounts, bool SetupCodeRequired = true, bool DemoOneClick = false);

public sealed record DemoAccountDto(string RoleName, string Email, string RoleKey = "", string DisplayName = "");

/// <summary>Creates the organization, its first workspace and the first administrator on an empty installation.</summary>
public sealed record SetupRequest(string SetupCode, string OrganizationName, string WorkspaceName, string AdminName, string AdminEmail,
    string AdminPassword);

// ── Invitations and passwords ───────────────────────────────────────────────────────────────────────────

/// <summary>What an invitation link is for, shown before the person accepts it.</summary>
public sealed record InvitationPreviewDto(string Email, string DisplayName, string WorkspaceName, string OrganizationName, string RoleName,
    bool AccountExists, DateTimeOffset ExpiresAt);

/// <summary>Password is a new password for a new account, or the existing account's password to confirm it is theirs.</summary>
public sealed record AcceptInvitationRequest(string Token, string Password);

public sealed record ResetPasswordRequest(Guid UserId, string Token, string NewPassword);

public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);
public sealed record DemoSignInRequest(string Email);
