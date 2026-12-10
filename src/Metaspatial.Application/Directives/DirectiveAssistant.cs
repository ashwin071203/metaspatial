using System.Collections.Concurrent;
using Metaspatial.Contracts.Directives;
using Metaspatial.Domain.Inventory;

namespace Metaspatial.Application.Directives;

/// <summary>
/// Reads a free-form directive with a language model (Claude in production). It only proposes a reading: the result is a
/// draft that <see cref="DirectiveAiReader"/> validates against the workspace catalogue before anything uses it.
/// </summary>
public interface IDirectiveAssistant
{
    bool IsEnabled { get; }
    /// <summary>The model id, for display and audit.</summary>
    string? Model { get; }
    /// <summary>Throws <see cref="AssistantUnavailableException"/> when the model cannot give a usable reading.</summary>
    Task<AssistantDraft> ReadAsync(AssistantRequest request, CancellationToken ct);
}

public sealed record AssistantRequest(string Text, ParseCatalog Catalog, DateTimeOffset SimulationTime);

/// <summary>What the model proposes. Every field is untrusted until validated.</summary>
public sealed record AssistantDraft(
    bool Actionable, string? Intent, IReadOnlyList<string> Sites, IReadOnlyList<string> Categories, IReadOnlyList<string> Skus,
    int? HorizonDays, decimal? BudgetInr, decimal? SurgePercent, bool Urgent,
    IReadOnlyList<AssistantEvidence> Evidence, IReadOnlyList<string> Assumptions, string? Problem);

/// <summary>A phrase from the directive and what the model took it to mean.</summary>
public sealed record AssistantEvidence(string Kind, string Text, string Label);

/// <summary>The model could not be reached or gave no usable answer; callers fall back to the rule-based reading.</summary>
public sealed class AssistantUnavailableException(string reason, Exception? inner = null) : Exception(reason, inner);

/// <summary>Used when no API key is configured.</summary>
public sealed class DisabledDirectiveAssistant : IDirectiveAssistant
{
    public bool IsEnabled => false;
    public string? Model => null;
    public Task<AssistantDraft> ReadAsync(AssistantRequest request, CancellationToken ct) =>
        throw new AssistantUnavailableException("AI reading is not configured on this server.");
}

/// <summary>
/// Turns a model draft into the same interpretation the rule-based parser produces, keeping only what can be checked:
/// known site codes, categories and SKUs; horizon, budget and surge inside the parser's limits; and evidence phrases that
/// really occur in the text. Anything dropped is reported in the notes.
/// </summary>
public static class DirectiveAiReader
{
    public const int MaxNotes = 6;
    private static readonly string[] Intents = ["replenish", "surge", "rebalance", "assess"];
    private static readonly string[] EvidenceKinds = ["intent", "site", "category", "sku", "horizon", "budget", "surge", "urgency"];

    public static DirectiveInterpretationDto Validate(AssistantDraft draft, string text, ParseCatalog catalog, string? model)
    {
        var notes = new List<string>();
        var intent = Intents.FirstOrDefault(i => string.Equals(i, draft.Intent, StringComparison.OrdinalIgnoreCase));

        var sites = new List<string>();
        foreach (var s in draft.Sites.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var match = catalog.Sites.FirstOrDefault(x => x.Code.Equals(s, StringComparison.OrdinalIgnoreCase));
            if (match.Code is null) notes.Add($"Ignored a site the model suggested that does not exist here (“{Clip(s)}”).");
            else sites.Add(match.Code);
        }

        var categories = new List<string>();
        foreach (var c in draft.Categories.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var known = catalog.CategoryNames.FirstOrDefault(x => x.Equals(c, StringComparison.OrdinalIgnoreCase));
            if (known is not null) categories.Add(known);
            else notes.Add($"Ignored an unknown product category (“{Clip(c)}”).");
        }

        var skus = new List<string>();
        foreach (var k in draft.Skus.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var sku = catalog.Skus.FirstOrDefault(x => x.Equals(k, StringComparison.OrdinalIgnoreCase));
            if (sku is null) notes.Add($"Ignored a SKU that is not in this workspace (“{Clip(k)}”).");
            else skus.Add(sku);
        }

        var horizon = draft.HorizonDays ?? DirectiveParser.DefaultHorizonDays;
        if (draft.HorizonDays is null) notes.Add($"No time frame given — planning over the next {DirectiveParser.DefaultHorizonDays} days.");
        if (horizon > DirectiveParser.MaxHorizonDays) { notes.Add($"Horizon capped at {DirectiveParser.MaxHorizonDays} days."); horizon = DirectiveParser.MaxHorizonDays; }
        if (horizon < 1) horizon = 1;

        decimal? budget = draft.BudgetInr is > 0 and < 1_000_000_000_000m ? Math.Round(draft.BudgetInr.Value, 0) : null;
        if (draft.BudgetInr is not null && budget is null) notes.Add("Ignored a budget that was not a positive amount.");

        decimal? surge = draft.SurgePercent is > 0 and <= 300 ? Math.Round(draft.SurgePercent.Value, 1) : null;
        if (draft.SurgePercent is not null && surge is null) notes.Add("Ignored a demand surge outside +1% to +300%.");
        if (intent == "surge" && surge is null)
        {
            surge = DirectiveParser.DefaultSurgePercent;
            notes.Add($"No surge size given — assuming demand {DirectiveParser.DefaultSurgePercent:0}% above normal.");
        }
        if (intent != "surge") surge = null;

        // Evidence must quote the directive; anything else is dropped rather than shown as if the user had said it.
        var tokens = new List<InterpretedToken>();
        foreach (var e in draft.Evidence.Take(24))
        {
            var kind = EvidenceKinds.FirstOrDefault(k => string.Equals(k, e.Kind, StringComparison.OrdinalIgnoreCase));
            var phrase = (e.Text ?? "").Trim();
            if (kind is null || phrase.Length is 0 or > 120 || text.IndexOf(phrase, StringComparison.OrdinalIgnoreCase) < 0) continue;
            tokens.Add(new InterpretedToken(kind, phrase, Clip((e.Label ?? "").Trim(), 60)));
        }
        tokens = tokens.DistinctBy(t => (t.Kind, t.Text.ToLowerInvariant()))
            .OrderBy(t => text.IndexOf(t.Text, StringComparison.OrdinalIgnoreCase)).ToList();

        foreach (var a in draft.Assumptions.Take(MaxNotes)) if (!string.IsNullOrWhiteSpace(a)) notes.Add(Clip(a.Trim(), 200));
        if (sites.Count == 0) notes.Add("No site named — covering every site in the network.");
        if (categories.Count == 0 && skus.Count == 0) notes.Add("No products named — covering every SKU.");

        var req = new DirectiveRequirements(intent ?? "replenish", sites, categories, skus, horizon, budget, surge, draft.Urgent);
        if (!draft.Actionable || intent is null)
        {
            var problem = string.IsNullOrWhiteSpace(draft.Problem)
                ? "The AI couldn’t tell what you want done. Say whether to prevent stock-outs, prepare for a surge, rebalance stock or assess risk."
                : Clip(draft.Problem.Trim(), 300);
            return new DirectiveInterpretationDto(req, "—", "", tokens, notes.Distinct().Take(10).ToList(), false, problem, "ai", model);
        }
        return new DirectiveInterpretationDto(req, DirectiveParser.IntentLabel(intent), DirectiveParser.Restate(req), tokens,
            notes.Distinct().Take(10).ToList(), true, null, "ai", model);
    }

    private static string Clip(string s, int max = 40) => s.Length <= max ? s : s[..max] + "…";
}

/// <summary>
/// Remembers AI readings briefly, so submitting a directive uses exactly the reading the user saw (and pays for it once).
/// Keyed by workspace, user and the exact text.
/// </summary>
public sealed class AiReadingCache
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);
    private const int MaxEntries = 2_000;
    private readonly ConcurrentDictionary<(Guid, Guid, string), (DirectiveInterpretationDto Reading, DateTimeOffset At)> entries = new();

    public void Put(Guid workspaceId, Guid userId, string text, DirectiveInterpretationDto reading)
    {
        if (entries.Count >= MaxEntries) Sweep();
        entries[(workspaceId, userId, text)] = (reading, DateTimeOffset.UtcNow);
    }

    public DirectiveInterpretationDto? Get(Guid workspaceId, Guid userId, string text) =>
        entries.TryGetValue((workspaceId, userId, text), out var e) && DateTimeOffset.UtcNow - e.At < Lifetime ? e.Reading : null;

    private void Sweep()
    {
        var cutoff = DateTimeOffset.UtcNow - Lifetime;
        foreach (var (k, v) in entries) if (v.At < cutoff) entries.TryRemove(k, out _);
        if (entries.Count >= MaxEntries) entries.Clear();
    }
}
