using Metaspatial.Application.Directives;
using Metaspatial.Tests.Api;

namespace Metaspatial.Tests.Domain;

/// <summary>The checks applied to whatever the model proposes before anything uses it.</summary>
public class DirectiveAiReaderTests
{
    private static readonly ParseCatalog Catalog = new(
        [("CHN-HUB", "Chennai", true), ("BLR-DC", "Bengaluru", false), ("CBE-DC", "Coimbatore", false)],
        ["SPH-VNO-128", "TV-ZEN-55"], Categories: ["Smartphones", "Televisions", "Laptops"]);

    private static readonly string Text = "Kovai needs phones topped up before Pongal, keep it under 2 lakh";

    [Fact]
    public void Keeps_known_values_and_normalises_their_case()
    {
        var r = DirectiveAiReader.Validate(FakeDirectiveAssistant.Draft("Replenish", sites: ["cbe-dc"], categories: ["smartphones"],
            skus: ["sph-vno-128"], horizon: 10, budget: 200_000.4m), Text, Catalog, "m");
        Assert.True(r.IsActionable);
        Assert.Equal("replenish", r.Requirements.Intent);
        Assert.Equal(["CBE-DC"], r.Requirements.WarehouseCodes);
        Assert.Equal(["Smartphones"], r.Requirements.Categories);
        Assert.Equal(["SPH-VNO-128"], r.Requirements.Skus);
        Assert.Equal(200_000m, r.Requirements.BudgetInr);
        Assert.Equal("ai", r.Source);
        Assert.Equal("m", r.Model);
    }

    [Fact]
    public void Drops_unknown_sites_categories_and_skus_with_a_note()
    {
        var r = DirectiveAiReader.Validate(FakeDirectiveAssistant.Draft("replenish", sites: ["PUNE-DC"], categories: ["Drones"], skus: ["XX-1"]),
            Text, Catalog, "m");
        Assert.Empty(r.Requirements.WarehouseCodes);
        Assert.Empty(r.Requirements.Categories);
        Assert.Empty(r.Requirements.Skus);
        Assert.Contains(r.Notes, n => n.Contains("PUNE-DC"));
        Assert.Contains(r.Notes, n => n.Contains("Drones"));
        Assert.Contains(r.Notes, n => n.Contains("XX-1"));
        Assert.Contains(r.Notes, n => n.Contains("every site"));
    }

    [Theory]
    [InlineData(null, 7)]
    [InlineData(0, 1)]
    [InlineData(-4, 1)]
    [InlineData(45, 30)]
    [InlineData(12, 12)]
    public void Clamps_the_horizon(int? given, int expected) =>
        Assert.Equal(expected, DirectiveAiReader.Validate(FakeDirectiveAssistant.Draft("assess", horizon: given), Text, Catalog, "m").Requirements.HorizonDays);

    [Theory]
    [InlineData("surge", null, 25)]
    [InlineData("surge", 40, 40)]
    [InlineData("surge", 500, 25)]
    [InlineData("surge", -10, 25)]
    [InlineData("replenish", 40, null)]
    public void Surge_is_bounded_and_only_kept_for_surge_intent(string intent, int? given, int? expected) =>
        Assert.Equal((decimal?)expected,
            DirectiveAiReader.Validate(FakeDirectiveAssistant.Draft(intent, surge: given), Text, Catalog, "m").Requirements.DemandSurgePercent);

    [Fact]
    public void Rejects_non_positive_budgets()
    {
        var r = DirectiveAiReader.Validate(FakeDirectiveAssistant.Draft("replenish", budget: -5), Text, Catalog, "m");
        Assert.Null(r.Requirements.BudgetInr);
        Assert.Contains(r.Notes, n => n.Contains("budget"));
    }

    [Fact]
    public void Keeps_only_evidence_that_quotes_the_directive_in_text_order()
    {
        var r = DirectiveAiReader.Validate(FakeDirectiveAssistant.Draft("replenish", evidence:
        [
            new("budget", "under 2 lakh", "≤ ₹2,00,000"),
            new("site", "Kovai", "Coimbatore"),
            new("site", "Madurai", "made up"),
            new("weather", "Pongal", "unknown kind"),
        ]), Text, Catalog, "m");
        Assert.Equal(["Kovai", "under 2 lakh"], r.Tokens.Select(t => t.Text));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("teleport", true)]
    [InlineData("replenish", false)]
    public void Is_not_actionable_without_a_known_intent_or_when_the_model_declines(string? intent, bool actionable)
    {
        var r = DirectiveAiReader.Validate(FakeDirectiveAssistant.Draft(intent, actionable: actionable), Text, Catalog, "m");
        Assert.False(r.IsActionable);
        Assert.False(string.IsNullOrWhiteSpace(r.Problem));
    }
}
