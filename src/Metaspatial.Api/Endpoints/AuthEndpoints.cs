using Metaspatial.Api.Security;
using Metaspatial.Application.Access;
using Metaspatial.Contracts.Auth;
using Metaspatial.Domain.Audit;
using Metaspatial.Infrastructure.Identity;
using Metaspatial.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;

namespace Metaspatial.Api.Endpoints;

public static class AuthEndpoints
{
    public static void MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        var auth = app.MapGroup("/api/v1/auth").WithTags("Authentication");

        auth.MapPost("/login", async (LoginRequest req, SignInManager<AppUser> signIn, UserManager<AppUser> users,
            AccessService access, AppDbContext db, TenantContext tenant, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(req.Email) || string.IsNullOrWhiteSpace(req.Password) || req.Email.Length > 256 || req.Password.Length > 256)
                return Results.Problem(statusCode: 400, title: "Email and password are required.");

            var user = await users.FindByEmailAsync(req.Email.Trim());
            // Hash anyway for unknown emails, so response time does not reveal which accounts exist.
            if (user is null) _ = users.PasswordHasher.HashPassword(new AppUser(), req.Password);
            var result = user is null ? SignInResult.Failed : await signIn.CheckPasswordSignInAsync(user, req.Password, lockoutOnFailure: true);

            if (!result.Succeeded)
            {
                // Same response for unknown users and wrong passwords, so accounts cannot be enumerated.
                db.AuditEvents.Add(new AuditEvent(null, null, user?.Id, user?.DisplayName ?? "unknown", "auth.login", "User", user?.Id.ToString(),
                    AuditOutcome.Failed, null, null, result.IsLockedOut ? "Account locked" : "Invalid credentials", tenant.CorrelationId));
                await db.SaveChangesAsync(ct);
                return result.IsLockedOut
                    ? Results.Problem(statusCode: 423, title: "Account temporarily locked after repeated failed attempts. Try again later.")
                    : Results.Problem(statusCode: 401, title: "Invalid email or password.");
            }

            await signIn.SignInAsync(user!, isPersistent: false);
            db.AuditEvents.Add(new AuditEvent(null, null, user!.Id, user.DisplayName, "auth.login", "User", user.Id.ToString(),
                AuditOutcome.Success, null, null, null, tenant.CorrelationId));
            await db.SaveChangesAsync(ct);

            return Results.Ok(new MeResponse(user.Id, user.Email!, user.DisplayName, await access.GetMembershipsAsync(user.Id, ct)));
        })
        .AllowAnonymous()
        .RequireRateLimiting("login")
        .Produces<MeResponse>();

        // Showcase mode: sign in as a fictional demo user with one click (no password), so visitors can explore without an account.
        auth.MapPost("/demo", async (DemoSignInRequest req, AccountService accounts, SignInManager<AppUser> signIn, AccessService access,
            TenantContext tenant, CancellationToken ct) =>
        {
            var user = await accounts.DemoSignInAsync(req.Email, tenant.CorrelationId, ct);
            await signIn.SignInAsync(user, isPersistent: false);
            return Results.Ok(new MeResponse(user.Id, user.Email!, user.DisplayName, await access.GetMembershipsAsync(user.Id, ct)));
        })
        .AllowAnonymous()
        .RequireRateLimiting("login")
        .Produces<MeResponse>();

        auth.MapPost("/password/change", async (ChangePasswordRequest req, HttpContext http, AccountService accounts, SignInManager<AppUser> signIn,
            TenantContext tenant, CancellationToken ct) =>
        {
            var userId = http.User.GetUserId();
            if (userId is null) return Results.Unauthorized();
            var changed = await accounts.ChangePasswordAsync(userId.Value, req, tenant.CorrelationId, ct);
            // The new security stamp ends every other session; re-issue this one so the person who changed it stays signed in.
            await signIn.RefreshSignInAsync(changed);
            return Results.NoContent();
        })
        .RequireAuthorization()
        .RequireRateLimiting("login");

        auth.MapPost("/password/reset", async (ResetPasswordRequest req, AccountService accounts, SignInManager<AppUser> signIn, TenantContext tenant,
            CancellationToken ct) =>
        {
            var user = await accounts.ResetPasswordAsync(req, tenant.CorrelationId, ct);
            await signIn.SignOutAsync();
            return Results.NoContent();
        })
        .AllowAnonymous()
        .RequireRateLimiting("login");

        auth.MapGet("/invitations/{token}", (string token, AccountService accounts, CancellationToken ct) => accounts.PreviewInvitationAsync(token, ct))
            .AllowAnonymous()
            .RequireRateLimiting("login")
            .Produces<InvitationPreviewDto>();

        auth.MapPost("/invitations/accept", async (AcceptInvitationRequest req, AccountService accounts, SignInManager<AppUser> signIn,
            AccessService access, TenantContext tenant, CancellationToken ct) =>
        {
            var user = await accounts.AcceptInvitationAsync(req, tenant.CorrelationId, ct);
            await signIn.SignInAsync(user, isPersistent: false);
            return Results.Ok(new MeResponse(user.Id, user.Email!, user.DisplayName, await access.GetMembershipsAsync(user.Id, ct)));
        })
        .AllowAnonymous()
        .RequireRateLimiting("login")
        .Produces<MeResponse>();

        auth.MapPost("/logout", async (SignInManager<AppUser> signIn) =>
        {
            await signIn.SignOutAsync();
            return Results.NoContent();
        }).RequireAuthorization();

        auth.MapGet("/me", async (HttpContext http, UserManager<AppUser> users, AccessService access, CancellationToken ct) =>
        {
            var userId = http.User.GetUserId();
            var user = userId is null ? null : await users.FindByIdAsync(userId.Value.ToString());
            if (user is null) return Results.Unauthorized();
            return Results.Ok(new MeResponse(user.Id, user.Email!, user.DisplayName, await access.GetMembershipsAsync(user.Id, ct)));
        })
        .RequireAuthorization()
        .Produces<MeResponse>();
    }
}

public static class SystemEndpoints
{
    public static void MapSystemEndpoints(this IEndpointRouteBuilder app)
    {
        var system = app.MapGroup("/api/v1/system").WithTags("System");

        // Tells the sign-in page whether this installation still needs first-run setup and whether demo accounts exist.
        system.MapGet("/status", (HttpContext http, AccountService accounts, CancellationToken ct) => accounts.StatusAsync(LocalRequest.Is(http), ct))
            .AllowAnonymous()
            .Produces<SystemStatusDto>();

        system.MapPost("/setup", async (SetupRequest req, HttpContext http, AccountService accounts, SignInManager<AppUser> signIn, AccessService access,
            TenantContext tenant, CancellationToken ct) =>
        {
            var user = await accounts.SetupAsync(req, LocalRequest.Is(http), tenant.CorrelationId, ct);
            await signIn.SignInAsync(user, isPersistent: false);
            return Results.Ok(new MeResponse(user.Id, user.Email!, user.DisplayName, await access.GetMembershipsAsync(user.Id, ct)));
        })
        .AllowAnonymous()
        .RequireRateLimiting("login")
        .Produces<MeResponse>();
    }
}
