using Metaspatial.Api.Security;
using Metaspatial.Application.Knowledge;
using Metaspatial.Contracts;
using Metaspatial.Contracts.Knowledge;
using Metaspatial.Domain.Access;
using Metaspatial.Domain.Common;

namespace Metaspatial.Api.Endpoints;

/// <summary>
/// The document copilot under /api/v1/workspaces/{workspaceId}/knowledge. Reading and asking need knowledge.read (and only documents
/// shared with the caller's role are searched); uploading, restricting and deleting need knowledge.manage.
/// </summary>
public static class KnowledgeEndpoints
{
    public static void MapKnowledgeEndpoints(this RouteGroupBuilder ws)
    {
        var g = ws.MapGroup("/knowledge").WithTags("Knowledge");

        // multipart/form-data: file (required), title (optional), roles (optional, comma-separated role keys).
        g.MapPost("/documents", async (Guid workspaceId, HttpRequest request, KnowledgeService s, CancellationToken ct) =>
            {
                if (!request.HasFormContentType) throw new DomainException("Send the file as multipart/form-data.");
                if (request.ContentLength > KnowledgeService.MaxUploadBytes + 64 * 1024)
                    throw new DomainException($"The file is larger than {KnowledgeService.MaxUploadBytes / (1024 * 1024)} MB.");
                var form = await request.ReadFormAsync(ct);
                var file = form.Files.GetFile("file") ?? throw new DomainException("Choose a file to upload.");
                if (file.Length > KnowledgeService.MaxUploadBytes)
                    throw new DomainException($"The file is larger than {KnowledgeService.MaxUploadBytes / (1024 * 1024)} MB.");
                var roles = form["roles"].ToString().Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                await using var stream = file.OpenReadStream();
                var doc = await s.UploadAsync(stream, file.FileName, form["title"].ToString(), roles, ct);
                return Results.Created($"/api/v1/workspaces/{workspaceId}/knowledge/documents/{doc.Id}", doc);
            })
            .RequirePermission(Permissions.KnowledgeManage).Produces<KnowledgeDocumentDto>(StatusCodes.Status201Created)
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(KnowledgeService.MaxUploadBytes + 64 * 1024));

        g.MapGet("/documents", (KnowledgeService s, CancellationToken ct) => s.ListAsync(ct))
            .RequirePermission(Permissions.KnowledgeRead).Produces<IReadOnlyList<KnowledgeDocumentDto>>();

        g.MapGet("/documents/{id:guid}", (Guid id, int? from, KnowledgeService s, CancellationToken ct) => s.GetAsync(id, from, ct))
            .RequirePermission(Permissions.KnowledgeRead).Produces<KnowledgeDocumentDetailDto>();

        g.MapPut("/documents/{id:guid}/access", (Guid id, RestrictDocumentRequest req, KnowledgeService s, CancellationToken ct) => s.RestrictAsync(id, req, ct))
            .RequirePermission(Permissions.KnowledgeManage).Produces<KnowledgeDocumentDto>();

        g.MapDelete("/documents/{id:guid}", async (Guid id, KnowledgeService s, CancellationToken ct) =>
            {
                await s.DeleteAsync(id, ct);
                return Results.NoContent();
            })
            .RequirePermission(Permissions.KnowledgeManage).Produces(StatusCodes.Status204NoContent);

        g.MapPost("/ask", (AskRequest req, KnowledgeService s, CancellationToken ct) => s.AskAsync(req, ct))
            .RequirePermission(Permissions.KnowledgeRead).Produces<AskResponseDto>();

        g.MapGet("/questions", (int? page, int? pageSize, KnowledgeService s, CancellationToken ct) => s.HistoryAsync(page, pageSize, ct))
            .RequirePermission(Permissions.KnowledgeRead).Produces<PagedResult<KnowledgeQuerySummaryDto>>();
    }
}
