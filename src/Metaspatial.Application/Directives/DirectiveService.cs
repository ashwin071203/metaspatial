using System.Text.Json;
using System.Text.Json.Serialization;
using Metaspatial.Application.Abstractions;
using Metaspatial.Application.Access;
using Metaspatial.Contracts.Directives;
using Metaspatial.Domain.Audit;
using Metaspatial.Domain.Common;
using Metaspatial.Domain.Directives;
using Metaspatial.Domain.Network;
using Microsoft.EntityFrameworkCore;

namespace Metaspatial.Application.Directives;

/// <summary>Hands submitted directives to the AI workforce (an in-process background queue in the API).</summary>
public interface IDirectiveQueue
{
    ValueTask EnqueueAsync(Guid workspaceId, Guid directiveId, CancellationToken ct);
}

/// <summary>Pushes directive progress to connected clients (SignalR in the API).</summary>
public interface IDirectiveNotifier
{
    Task PublishAsync(Guid workspaceId, DirectiveSummaryDto directive, CancellationToken ct);
}

public sealed class DirectiveService(IAppDbContext db, ITenantContext tenant, IDirectiveQueue queue, IAuditLog audit,
    IDirectiveAssistant assistant, AiReadingCache aiCache, WorkspaceClock clock, Intelligence.IMlService ml)
{
    public const int MaxPage = 100;

    /// <summary>Serializer for stored plan and interpretation JSON; shared by every module that reads it.</summary>
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    public async Task<DirectiveInterpretationDto> ParseAsync(DirectiveTextRequest request, CancellationToken ct)
    {
        var text = request.Text ?? "";
        if (text.Length > Directive.MaxTextLength) throw new DomainException($"Directives are limited to {Directive.MaxTextLength} characters.");
        return DirectiveParser.Parse(text, await CatalogAsync(ct));
    }

    public AssistantStatusDto AssistantStatus() => new(assistant.IsEnabled, assistant.Model);

    /// <summary>
    /// Reads the directive with the AI assistant and validates the result. When the assistant is off, fails or declines, the
    /// rule-based reading is returned instead, with a note saying why, so the user is never left without an answer.
    /// </summary>
    public async Task<DirectiveInterpretationDto> InterpretWithAiAsync(DirectiveTextRequest request, CancellationToken ct)
    {
        var text = (request.Text ?? "").Trim();
        if (text.Length == 0) throw new DomainException("Type a directive first.");
        if (text.Length > Directive.MaxTextLength) throw new DomainException($"Directives are limited to {Directive.MaxTextLength} characters.");
        var user = tenant.UserId ?? throw new ForbiddenException("A signed-in user is required.");
        var wsId = tenant.RequireWorkspace();
        if (aiCache.Get(wsId, user, text) is { } cached) return cached;

        var catalog = await CatalogAsync(ct);
        var rules = DirectiveParser.Parse(text, catalog);
        if (!assistant.IsEnabled) return rules with { Notes = [.. rules.Notes, "AI reading is not configured on this server; this is the built-in reading."] };

        var now = (await clock.GetAsync(ct)).Now;
        try
        {
            var draft = await assistant.ReadAsync(new AssistantRequest(text, catalog, now), ct);
            var reading = DirectiveAiReader.Validate(draft, text, catalog, assistant.Model);
            aiCache.Put(wsId, user, text, reading);
            return reading;
        }
        catch (AssistantUnavailableException ex)
        {
            return rules with { Notes = [.. rules.Notes, $"AI reading unavailable ({ex.Message}); this is the built-in reading."] };
        }
    }

    public async Task<DirectiveDetailDto> SubmitAsync(DirectiveTextRequest request, CancellationToken ct)
    {
        var interpretation = request.UseAi ? await InterpretWithAiAsync(request, ct) : await ParseAsync(request, ct);
        if (!interpretation.IsActionable) throw new DomainException(interpretation.Problem ?? "The directive could not be understood.");
        var workspaceId = tenant.RequireWorkspace();
        var ws = await db.Workspaces.AsNoTracking().SingleOrDefaultAsync(w => w.Id == workspaceId, ct)
                 ?? throw new NotFoundException("Workspace not found.");

        var count = await db.Directives.CountAsync(ct);
        var directive = new Directive(workspaceId, $"DIR-{count + 1:0000}", request.Text!, JsonSerializer.Serialize(interpretation, Json),
            tenant.UserId ?? throw new ForbiddenException("A signed-in user is required."), tenant.ActorName, ws.Now(clock.UtcNow));
        Workforce.PlanTasks(directive, interpretation.Requirements, optimiser: ml.Enabled);
        db.Directives.Add(directive);
        audit.Record("directive.submit", "Directive", directive.Id.ToString(), AuditOutcome.Success,
            after: new { directive.Number, directive.Text, interpretation.Requirements, source = interpretation.Source, model = interpretation.Model });
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Two submissions raced for the same number; the client can simply submit again.
            throw new ConflictException("Another directive was submitted at the same moment. Please submit again.");
        }

        await queue.EnqueueAsync(workspaceId, directive.Id, ct);
        return ToDetail(directive);
    }

    public async Task<IReadOnlyList<DirectiveSummaryDto>> ListAsync(int? limit, CancellationToken ct)
    {
        var rows = await db.Directives.AsNoTracking().Include(d => d.Tasks)
            .OrderByDescending(d => d.SubmittedAt).ThenByDescending(d => d.Number)
            .Take(Math.Clamp(limit ?? 30, 1, MaxPage)).ToListAsync(ct);
        return rows.Select(ToSummary).ToList();
    }

    public async Task<DirectiveDetailDto> GetAsync(Guid id, CancellationToken ct)
    {
        var d = await db.Directives.AsNoTracking().Include(x => x.Tasks).SingleOrDefaultAsync(x => x.Id == id, ct)
                ?? throw new NotFoundException("Directive not found.");
        return ToDetail(d);
    }

    private async Task<ParseCatalog> CatalogAsync(CancellationToken ct)
    {
        var sites = await db.Warehouses.AsNoTracking().OrderBy(w => w.Code)
            .Select(w => new { w.Code, w.City, w.Kind }).ToListAsync(ct);
        var products = await db.Products.AsNoTracking().OrderBy(p => p.Sku).Select(p => new { p.Sku, p.Name, p.Category }).ToListAsync(ct);
        return new ParseCatalog(sites.Select(s => (s.Code, s.City, s.Kind == WarehouseKind.Hub)).ToList(), products.Select(p => p.Sku).ToList(),
            products.Select(p => (p.Sku, p.Name, p.Category)).ToList(),
            await db.Categories.AsNoTracking().OrderBy(c => c.Name).Select(c => c.Name).ToListAsync(ct));
    }

    public static DirectiveSummaryDto ToSummary(Directive d)
    {
        var intent = JsonSerializer.Deserialize<DirectiveInterpretationDto>(d.InterpretationJson, Json)?.Requirements.Intent ?? "assess";
        return new DirectiveSummaryDto(d.Id, d.Number, d.Text, intent, d.Status.ToString(), d.SubmittedByName, d.SubmittedAt, d.SimulationTime,
            d.CompletedAt, d.Summary, d.Error, d.Tasks.Count(t => t.IsFinished), d.Tasks.Count);
    }

    public static DirectiveDetailDto ToDetail(Directive d)
    {
        var interpretation = JsonSerializer.Deserialize<DirectiveInterpretationDto>(d.InterpretationJson, Json)!;
        var tasks = d.Tasks.OrderBy(t => t.Sequence).Select(t => new AgentTaskDto(t.Id, t.Sequence, t.Key, t.Agent.ToString(), t.Title, t.DependsOn,
            t.Status.ToString(), t.Attempts, t.MaxAttempts, t.BudgetMs, t.StartedAt, t.FinishedAt, t.DurationMs, t.Summary, t.Error,
            t.OutputJson is null ? null : JsonSerializer.Deserialize<JsonElement>(t.OutputJson))).ToList();
        var plan = d.PlanJson is null ? null : JsonSerializer.Deserialize<PlanDto>(d.PlanJson, Json);
        return new DirectiveDetailDto(ToSummary(d), interpretation, tasks, plan);
    }
}
