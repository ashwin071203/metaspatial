using System.Globalization;
using System.Text.RegularExpressions;
using Metaspatial.Contracts.Directives;

namespace Metaspatial.Application.Directives;

/// <summary>What the parser can refer to: the workspace's sites and SKUs.</summary>
public sealed record ParseCatalog(IReadOnlyList<(string Code, string City, bool IsHub)> Sites, IReadOnlyCollection<string> Skus,
    IReadOnlyList<(string Sku, string Name, string Category)>? Products = null, IReadOnlyList<string>? Categories = null)
{
    /// <summary>The workspace's categories: as given, or those its products use.</summary>
    public IReadOnlyList<string> CategoryNames => Categories
        ?? (Products ?? []).Select(p => p.Category).Where(c => c.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Order().ToList();
}

/// <summary>
/// Deterministic, rule-based directive understanding (no external AI). Every element of the interpretation records the
/// words it came from, so users can see exactly what was understood — and what was assumed.
/// </summary>
public static partial class DirectiveParser
{
    public const int DefaultHorizonDays = 7;
    public const int MaxHorizonDays = 30;
    public const decimal DefaultSurgePercent = 25;

    private static readonly Dictionary<string, string> IntentLabels = new()
    {
        ["replenish"] = "Prevent stock-outs",
        ["surge"] = "Prepare for a demand surge",
        ["rebalance"] = "Rebalance stock between sites",
        ["assess"] = "Assess stock-out risk",
    };

    /// <summary>Everyday words for common categories, used when the workspace has a category of that name.</summary>
    private static readonly (string Category, string Pattern)[] CategoryWords =
    [
        ("Smartphones", @"smart\s?phones?|phones?|mobiles?|handsets?"),
        ("Laptops", @"laptops?|notebooks?"),
        ("Televisions", @"televisions?|tvs?"),
        ("Audio", @"audio|headphones?|earbuds?|earphones?|speakers?"),
        ("Networking", @"networking|routers?|wi-?fi|mesh"),
        ("Accessories", @"accessor(?:y|ies)|chargers?|cables?|power\s?banks?"),
        ("Appliances", @"appliances?"),
        ("Wearables", @"wearables?|smart\s?watch(?:es)?|watch(?:es)?|fitness\s?bands?"),
    ];

    private static readonly Dictionary<string, string[]> CityAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Bengaluru"] = ["bangalore", "blr"],
        ["Coimbatore"] = ["kovai", "cbe"],
        ["Hyderabad"] = ["hyd"],
        ["Chennai"] = ["chn", "madras"],
    };

    public static DirectiveInterpretationDto Parse(string? input, ParseCatalog catalog)
    {
        var text = (input ?? "").Trim();
        var tokens = new List<InterpretedToken>();
        var notes = new List<string>();
        void Token(string kind, string matched, string label) => tokens.Add(new InterpretedToken(kind, matched.Trim(), label));

        if (text.Length == 0) return Empty("Type a directive, for example: “Prevent TV stock-outs in Coimbatore over the next 7 days within ₹5 lakh”.");
        if (text.Length > Domain.Directives.Directive.MaxTextLength)
            return Empty($"Directives are limited to {Domain.Directives.Directive.MaxTextLength} characters.");

        // ── Intent ──────────────────────────────────────────────────────────────────────────────────────
        var surgeWord = SurgeWords().Match(text);
        var rebalance = RebalanceWords().Match(text);
        var action = ActionWords().Match(text);
        var assess = AssessWords().Match(text);
        string? intent = null;
        if (rebalance.Success) { intent = "rebalance"; Token("intent", rebalance.Value, IntentLabels["rebalance"]); }
        else if (surgeWord.Success) { intent = "surge"; Token("intent", surgeWord.Value, IntentLabels["surge"]); }
        else if (action.Success) { intent = "replenish"; Token("intent", action.Value, IntentLabels["replenish"]); }
        else if (assess.Success) { intent = "assess"; Token("intent", assess.Value, IntentLabels["assess"]); }

        // ── Sites ───────────────────────────────────────────────────────────────────────────────────────
        var sites = new List<string>();
        var allSites = AllSitesWords().Match(text);
        foreach (var site in catalog.Sites)
        {
            var names = new List<string> { Regex.Escape(site.Code), Regex.Escape(site.City) };
            if (CityAliases.TryGetValue(site.City, out var aliases)) names.AddRange(aliases.Select(Regex.Escape));
            if (site.IsHub) names.Add(@"(?:the\s+)?hub");
            var m = Regex.Match(text, $@"(?<![\w-])(?:{string.Join("|", names)})(?![\w-])", RegexOptions.IgnoreCase);
            if (!m.Success) continue;
            sites.Add(site.Code);
            Token("site", m.Value, $"{site.City} ({site.Code})");
        }
        if (sites.Count == 0 && allSites.Success) Token("site", allSites.Value, "All sites");

        // ── Products ────────────────────────────────────────────────────────────────────────────────────
        // Everyday category words are recognised even when this workspace has no such category, so "protect laptops" in a
        // workspace without laptops is reported as matching nothing instead of being widened to every product.
        var categories = new List<string>();
        var candidates = CategoryWords.Select(w => w.Category)
            .Concat(catalog.CategoryNames.Where(n => !CategoryWords.Any(w => w.Category.Equals(n, StringComparison.OrdinalIgnoreCase))));
        foreach (var category in candidates)
        {
            var name = Regex.Escape(category).Replace(@"\ ", @"\s+");
            var words = CategoryWords.Where(w => w.Category.Equals(category, StringComparison.OrdinalIgnoreCase)).Select(w => w.Pattern)
                .Prepend($"{name}(?:e?s)?");
            var m = Regex.Match(text, $@"\b(?:{string.Join("|", words)})\b", RegexOptions.IgnoreCase);
            if (!m.Success) continue;
            categories.Add(category);
            Token("category", m.Value, category);
        }

        var skus = new List<string>();
        var siteCodes = new HashSet<string>(catalog.Sites.Select(s => s.Code), StringComparer.OrdinalIgnoreCase);
        foreach (Match m in SkuLike().Matches(text))
        {
            if (siteCodes.Contains(m.Value)) continue;
            var sku = catalog.Skus.FirstOrDefault(s => s.Equals(m.Value, StringComparison.OrdinalIgnoreCase));
            if (sku is null) { notes.Add($"“{m.Value}” is not a SKU in this workspace and was ignored."); continue; }
            if (skus.Contains(sku)) continue;
            skus.Add(sku);
            Token("sku", m.Value, sku);
        }

        // ── Horizon ─────────────────────────────────────────────────────────────────────────────────────
        int? horizon = null;
        var h = Horizon().Match(text);
        if (h.Success)
        {
            var n = h.Groups["n"].Success ? ParseCount(h.Groups["n"].Value) : 1;
            var unit = h.Groups["unit"].Value.ToLowerInvariant();
            horizon = unit.StartsWith("week") ? n * 7 : unit.StartsWith("fortnight") ? n * 14 : n;
            Token("horizon", h.Value, $"{horizon} days");
        }
        else if (WeekWords().Match(text) is { Success: true } w)
        {
            horizon = 7;
            Token("horizon", w.Value, "7 days");
        }
        if (horizon is null) { horizon = DefaultHorizonDays; notes.Add($"No time frame given — planning over the next {DefaultHorizonDays} days."); }
        if (horizon > MaxHorizonDays) { notes.Add($"Horizon capped at {MaxHorizonDays} days."); horizon = MaxHorizonDays; }
        if (horizon < 1) horizon = 1;

        // ── Budget ──────────────────────────────────────────────────────────────────────────────────────
        decimal? budget = null;
        var b = Budget().Match(text);
        if (b.Success && TryAmount(b, out var amount) && amount > 0)
        {
            budget = amount;
            Token("budget", b.Value, $"Budget ₹{FormatInr(amount)}");
        }

        // ── Demand surge ────────────────────────────────────────────────────────────────────────────────
        decimal? surge = null;
        var p = SurgePercent().Match(text);
        if (p.Success && decimal.TryParse(p.Groups["pct"].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out var pct) && pct is > 0 and <= 300)
        {
            surge = pct;
            Token("surge", p.Value, $"Demand +{pct:0.#}%");
            if (intent is "replenish" or null) { intent = "surge"; }
        }
        else if (intent == "surge")
        {
            surge = DefaultSurgePercent;
            notes.Add($"No surge size given — assuming demand {DefaultSurgePercent:0}% above normal. Add a figure such as “30% higher demand” to change it.");
        }

        // ── Urgency ─────────────────────────────────────────────────────────────────────────────────────
        var u = Urgent().Match(text);
        if (u.Success) Token("urgency", u.Value, "Urgent: favour speed");

        if (intent is null)
            return new DirectiveInterpretationDto(Requirements("replenish"), "—", "", tokens, notes, false,
                "I couldn’t tell what you want done. Start with an action such as “prevent stock-outs”, “prepare for a 30% surge”, " +
                "“rebalance stock” or “assess risk”.");

        if (sites.Count == 0 && !allSites.Success) notes.Add("No site named — covering every site in the network.");
        if (categories.Count == 0 && skus.Count == 0) notes.Add("No products named — covering every SKU.");
        if (intent == "rebalance" && budget is not null) notes.Add("Rebalancing moves existing stock; the budget limits transport spend only.");

        var req = Requirements(intent);
        return new DirectiveInterpretationDto(req, IntentLabels[intent], Restate(req), tokens.OrderBy(t => text.IndexOf(t.Text, StringComparison.OrdinalIgnoreCase)).ToList(),
            notes, true, null);

        DirectiveRequirements Requirements(string i) =>
            new(i, sites, categories, skus, horizon ?? DefaultHorizonDays, budget, surge, u.Success);

        DirectiveInterpretationDto Empty(string problem) =>
            new(new DirectiveRequirements("replenish", [], [], [], DefaultHorizonDays, null, null, false), "—", "", [], [], false, problem);
    }

    public static string IntentLabel(string intent) => IntentLabels.TryGetValue(intent, out var l) ? l : intent;

    public static string Restate(DirectiveRequirements r)
    {
        var what = r.Skus.Count > 0 ? string.Join(", ", r.Skus) : r.Categories.Count > 0 ? string.Join(", ", r.Categories) : "all products";
        var where = r.WarehouseCodes.Count > 0 ? string.Join(", ", r.WarehouseCodes) : "every site";
        var head = r.Intent switch
        {
            "surge" => $"Prepare {what} at {where} for demand {r.DemandSurgePercent:0.#}% above normal",
            "rebalance" => $"Rebalance {what} across {where}",
            "assess" => $"Assess stock-out risk for {what} at {where}",
            _ => $"Prevent stock-outs of {what} at {where}",
        };
        var tail = $" over the next {r.HorizonDays} day{(r.HorizonDays == 1 ? "" : "s")}";
        if (r.BudgetInr is { } b) tail += $", within ₹{FormatInr(b)}";
        if (r.Urgent) tail += ", prioritising speed";
        return head + tail + ".";
    }

    /// <summary>Indian-style rupee amounts: crore / lakh above 1 lakh, otherwise grouped digits (identical to Indian grouping below 1 lakh).</summary>
    public static string FormatInr(decimal v)
    {
        var abs = Math.Abs(v);
        var sign = v < 0 ? "−" : "";
        return sign + (abs >= 10_000_000 ? (abs / 10_000_000).ToString("0.##", CultureInfo.InvariantCulture) + " Cr"
            : abs >= 100_000 ? (abs / 100_000).ToString("0.##", CultureInfo.InvariantCulture) + " L"
            : abs.ToString("N0", CultureInfo.InvariantCulture));
    }

    private static int ParseCount(string s) => s.ToLowerInvariant() switch
    {
        "a" or "an" or "one" => 1, "two" => 2, "three" => 3, "four" => 4, "five" => 5, "six" => 6, "seven" => 7, "ten" => 10, "fourteen" => 14,
        var d => int.TryParse(d, out var n) ? n : 1,
    };

    private static bool TryAmount(Match m, out decimal amount)
    {
        amount = 0;
        var digits = m.Groups["amt"].Value.Replace(",", "");
        if (!decimal.TryParse(digits, NumberStyles.Number, CultureInfo.InvariantCulture, out var v)) return false;
        var unit = m.Groups["unit"].Value.ToLowerInvariant();
        amount = unit switch
        {
            "crore" or "crores" or "cr" => v * 10_000_000,
            "lakh" or "lakhs" or "lac" or "lacs" or "l" => v * 100_000,
            "k" or "thousand" => v * 1_000,
            _ => v,
        };
        return true;
    }

    [GeneratedRegex(@"\b(?:surge|spike|festiv(?:e|al)(?:\s+season)?|diwali|pongal|sale|promotion|promo|peak\s+season)\b", RegexOptions.IgnoreCase)]
    private static partial Regex SurgeWords();

    [GeneratedRegex(@"\b(?:re-?balance|balance\s+stock|redistribute|move\s+excess|shift\s+(?:excess\s+)?stock|transfer\s+excess)\b", RegexOptions.IgnoreCase)]
    private static partial Regex RebalanceWords();

    [GeneratedRegex(@"\b(?:prevent|avoid|stop|fix|cover|replenish|restock|top\s+up|refill|protect|secure|ensure|keep)\b", RegexOptions.IgnoreCase)]
    private static partial Regex ActionWords();

    [GeneratedRegex(@"\b(?:assess|analy[sz]e|review|check|report|show|which|what|how\s+(?:many|much|bad))\b", RegexOptions.IgnoreCase)]
    private static partial Regex AssessWords();

    [GeneratedRegex(@"\b(?:all\s+(?:sites|dcs|warehouses|locations)|(?:the\s+)?(?:whole\s+|entire\s+)?network|everywhere|every\s+site)\b", RegexOptions.IgnoreCase)]
    private static partial Regex AllSitesWords();

    [GeneratedRegex(@"\b[A-Z]{2,4}-[A-Z0-9]{1,6}(?:-[A-Z0-9]{1,6})*\b", RegexOptions.IgnoreCase)]
    private static partial Regex SkuLike();

    [GeneratedRegex(@"\b(?:(?:next|coming|for|over|within)\s+(?:the\s+)?(?:next\s+)?)?(?<n>\d{1,2}|a|an|one|two|three|four|five|six|seven|ten|fourteen)[\s-]+(?<unit>days?|weeks?|fortnights?)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Horizon();

    [GeneratedRegex(@"\b(?:this|next|coming)\s+week\b", RegexOptions.IgnoreCase)]
    private static partial Regex WeekWords();

    [GeneratedRegex(@"(?:(?:₹|rs\.?|inr)\s*(?<amt>\d[\d,]*(?:\.\d+)?)\s*(?<unit>crores?|cr|lakhs?|lacs?|l|k|thousand)?\b|(?<amt>\d[\d,]*(?:\.\d+)?)\s*(?<unit>crores?|cr|lakhs?|lacs?)\b)", RegexOptions.IgnoreCase)]
    private static partial Regex Budget();

    [GeneratedRegex(@"(?<pct>\d{1,3}(?:\.\d+)?)\s*(?:%|percent|per\s+cent)", RegexOptions.IgnoreCase)]
    private static partial Regex SurgePercent();

    [GeneratedRegex(@"\b(?:urgent(?:ly)?|asap|immediately|right\s+away|critical|today)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Urgent();
}
