using System.Security.Cryptography;
using System.Text;
using Metaspatial.Domain.Common;

namespace Metaspatial.Domain.Access;

/// <summary>
/// An administrator's invitation for someone to join a workspace with a role. The link carries a random token; only its
/// SHA-256 hash is stored, so a database leak does not expose usable links. Invitations expire and can be used once.
/// </summary>
public sealed class UserInvitation : Entity, IWorkspaceScoped
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(7);

    private UserInvitation() { }

    private UserInvitation(Guid workspaceId, string email, string displayName, Guid roleId, Guid invitedByUserId, string tokenHash, DateTimeOffset now)
    {
        WorkspaceId = workspaceId;
        Email = email;
        DisplayName = displayName;
        RoleId = roleId;
        InvitedByUserId = invitedByUserId;
        TokenHash = tokenHash;
        CreatedAt = now;
        ExpiresAt = now + Lifetime;
    }

    public Guid WorkspaceId { get; private set; }
    public string Email { get; private set; } = "";
    public string DisplayName { get; private set; } = "";
    public Guid RoleId { get; private set; }
    public Role? Role { get; private set; }
    public Guid InvitedByUserId { get; private set; }
    public string TokenHash { get; private set; } = "";
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset ExpiresAt { get; private set; }
    public DateTimeOffset? AcceptedAt { get; private set; }
    public DateTimeOffset? RevokedAt { get; private set; }

    /// <summary>Creates an invitation and returns the one-time token to put in the link (never stored).</summary>
    public static (UserInvitation Invitation, string Token) Create(Guid workspaceId, string email, string displayName, Guid roleId,
        Guid invitedByUserId, DateTimeOffset now)
    {
        email = NormalizeEmail(email);
        if (email.Length is < 3 or > 256 || !email.Contains('@')) throw new DomainException("Enter a valid email address.");
        displayName = (displayName ?? "").Trim();
        if (displayName.Length is < 1 or > 120) throw new DomainException("Enter the person's name (up to 120 characters).");
        var token = NewToken();
        return (new UserInvitation(workspaceId, email, displayName, roleId, invitedByUserId, Hash(token), now), token);
    }

    public bool IsPending(DateTimeOffset now) => AcceptedAt is null && RevokedAt is null && now < ExpiresAt;

    public string Status(DateTimeOffset now) =>
        AcceptedAt is not null ? "Accepted" : RevokedAt is not null ? "Revoked" : now >= ExpiresAt ? "Expired" : "Pending";

    public void Accept(DateTimeOffset now)
    {
        if (!IsPending(now)) throw new DomainException("This invitation is no longer valid. Ask an administrator for a new link.");
        AcceptedAt = now;
    }

    public void Revoke(DateTimeOffset now)
    {
        if (AcceptedAt is not null) throw new DomainException("This invitation has already been accepted.");
        RevokedAt ??= now;
    }

    /// <summary>Issues a fresh link (the old one stops working) and restarts the expiry.</summary>
    public string Renew(DateTimeOffset now)
    {
        if (AcceptedAt is not null) throw new DomainException("This invitation has already been accepted.");
        var token = NewToken();
        TokenHash = Hash(token);
        RevokedAt = null;
        CreatedAt = now;
        ExpiresAt = now + Lifetime;
        return token;
    }

    public static string NormalizeEmail(string email) => (email ?? "").Trim().ToLowerInvariant();

    public static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    internal static string NewToken() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
