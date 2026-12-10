using System.Security.Claims;
using Metaspatial.Application.Access;
using Metaspatial.Domain.Audit;
using Metaspatial.Infrastructure.Persistence;

namespace Metaspatial.Api.Security;

/// <summary>Declares the permission an endpoint requires inside a workspace.</summary>
public sealed record RequiredPermission(string Key);

/// <summary>Marks a workspace endpoint as available to any member (no specific permission).</summary>
public sealed record AnyWorkspaceMember;

public static class SecurityExtensions
{
    public static TBuilder RequirePermission<TBuilder>(this TBuilder builder, string permission) where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(new RequiredPermission(permission));

    public static TBuilder AllowAnyMember<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(new AnyWorkspaceMember());

    public static Guid? GetUserId(this ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;
}

/// <summary>
/// The tenant and RBAC security boundary for every /workspaces/{workspaceId} endpoint:
/// 1. the caller must be a member of the workspace (otherwise 404, so workspace IDs cannot be probed);
/// 2. the caller's role must grant the endpoint's declared permission (otherwise 403);
/// 3. endpoints without a declared permission are denied (fail closed).
/// Denials are written to the audit log.
/// </summary>
public sealed class WorkspaceAccessFilter(AccessService access, TenantContext tenant, AppDbContext db, ILogger<WorkspaceAccessFilter> log)
    : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var userId = http.User.GetUserId();
        if (userId is null) return Results.Unauthorized();

        if (!Guid.TryParse(http.GetRouteValue("workspaceId")?.ToString(), out var workspaceId))
            return Results.Problem(statusCode: 400, title: "Invalid workspace id.");

        var resolved = await access.ResolveAsync(userId.Value, workspaceId, http.RequestAborted);
        if (resolved is null)
        {
            await DenyAsync(workspaceId, http, "Not a member of the requested workspace.");
            return Results.Problem(statusCode: 404, title: "Workspace not found.");
        }

        tenant.SetWorkspace(resolved);

        var endpoint = http.GetEndpoint();
        var required = endpoint?.Metadata.GetOrderedMetadata<RequiredPermission>() ?? [];
        var anyMember = endpoint?.Metadata.GetMetadata<AnyWorkspaceMember>() is not null;

        if (required.Count == 0 && !anyMember)
        {
            log.LogError("Endpoint {Endpoint} has no permission declaration; denying.", endpoint?.DisplayName);
            return Results.Problem(statusCode: 403, title: "Access denied.");
        }

        var missing = required.Where(r => !tenant.HasPermission(r.Key)).Select(r => r.Key).ToList();
        if (missing.Count > 0)
        {
            await DenyAsync(workspaceId, http, $"Missing permission: {string.Join(", ", missing)}");
            return Results.Problem(statusCode: 403, title: "You do not have permission to perform this action.",
                extensions: new Dictionary<string, object?> { ["requiredPermissions"] = missing });
        }

        return await next(context);
    }

    private async Task DenyAsync(Guid workspaceId, HttpContext http, string reason)
    {
        log.LogWarning("Authorization denied for user {UserId} on {Method} {Path}: {Reason}",
            tenant.UserId, http.Request.Method, http.Request.Path, reason);
        var route = (http.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? http.Request.Path.Value ?? "";
        var resource = $"{http.Request.Method} {route.Replace("/api/v1/workspaces/{workspaceId:guid}", "")}";
        db.AuditEvents.Add(new AuditEvent(tenant.OrganizationId, workspaceId, tenant.UserId, tenant.ActorName, "authorization.denied",
            "Endpoint", resource.Length > 64 ? resource[..64] : resource, AuditOutcome.Denied, null, null, reason, tenant.CorrelationId));
        await db.SaveChangesAsync(http.RequestAborted);
    }
}
