using System.Text.Json;
using Metaspatial.Application.Abstractions;
using Metaspatial.Application.Access;
using Metaspatial.Domain.Audit;
using Metaspatial.Infrastructure.Persistence;

namespace Metaspatial.Infrastructure.Audit;

internal sealed class AuditLog(AppDbContext db, ITenantContext tenant) : IAuditLog
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public void Record(string action, string resourceType, string? resourceId, AuditOutcome outcome,
        object? before = null, object? after = null, string? detail = null) =>
        db.AuditEvents.Add(Create(action, resourceType, resourceId, outcome, before, after, detail));

    public async Task RecordNowAsync(string action, string resourceType, string? resourceId, AuditOutcome outcome, string? detail = null,
        CancellationToken ct = default)
    {
        db.AuditEvents.Add(Create(action, resourceType, resourceId, outcome, null, null, detail));
        await db.SaveChangesAsync(ct);
    }

    private AuditEvent Create(string action, string resourceType, string? resourceId, AuditOutcome outcome,
        object? before, object? after, string? detail) =>
        new(tenant.OrganizationId, tenant.WorkspaceId, tenant.UserId, tenant.ActorName, action, resourceType, resourceId, outcome,
            before is null ? null : JsonSerializer.Serialize(before, Json),
            after is null ? null : JsonSerializer.Serialize(after, Json),
            detail, tenant.CorrelationId);
}
