using Metaspatial.Application.Directives;
using Metaspatial.Domain.Common;
using Metaspatial.Domain.Directives;

namespace Metaspatial.Tests.Domain;

public class DirectiveParserTests
{
    private static readonly ParseCatalog Catalog = new(
        [("CHN-HUB", "Chennai", true), ("BLR-DC", "Bengaluru", false), ("HYD-DC", "Hyderabad", false), ("CBE-DC", "Coimbatore", false)],
        ["SPH-VNO-128", "TV-ZEN-55"]);

    [Fact]
    public void Extracts_intent_site_category_horizon_and_budget()
    {
        var r = DirectiveParser.Parse("Prevent TV stock-outs in Coimbatore over the next 10 days within ₹2.5 lakh", Catalog);
        Assert.True(r.IsActionable);
        Assert.Equal("replenish", r.Requirements.Intent);
        Assert.Equal(["CBE-DC"], r.Requirements.WarehouseCodes);
        Assert.Equal(["Televisions"], r.Requirements.Categories);
        Assert.Equal(10, r.Requirements.HorizonDays);
        Assert.Equal(250_000m, r.Requirements.BudgetInr);
        Assert.False(r.Requirements.Urgent);
        Assert.Contains(r.Tokens, t => t.Kind == "site" && t.Text == "Coimbatore");
    }

    [Theory]
    [InlineData("Prepare for a 30% demand surge on phones in Bangalore", "surge", 30)]
    [InlineData("Diwali sale coming for laptops", "surge", 25)]
    [InlineData("Plan for 40 percent higher demand at the hub", "surge", 40)]
    public void Recognises_surges_with_and_without_a_figure(string text, string intent, int surge)
    {
        var r = DirectiveParser.Parse(text, Catalog);
        Assert.Equal(intent, r.Requirements.Intent);
        Assert.Equal(surge, r.Requirements.DemandSurgePercent);
    }

    [Fact]
    public void Rebalance_beats_other_intents_and_aliases_resolve()
    {
        var r = DirectiveParser.Parse("Rebalance smartphone stock between kovai and hyd urgently, rs 50k max", Catalog);
        Assert.Equal("rebalance", r.Requirements.Intent);
        Assert.Equal(["HYD-DC", "CBE-DC"], r.Requirements.WarehouseCodes);
        Assert.Equal(50_000m, r.Requirements.BudgetInr);
        Assert.True(r.Requirements.Urgent);
    }

    [Fact]
    public void Known_skus_are_kept_and_unknown_ones_are_noted_not_guessed()
    {
        var r = DirectiveParser.Parse("Protect SPH-VNO-128 and XYZ-999 for two weeks", Catalog);
        Assert.Equal(["SPH-VNO-128"], r.Requirements.Skus);
        Assert.Equal(14, r.Requirements.HorizonDays);
        Assert.Contains(r.Notes, n => n.Contains("XYZ-999"));
    }

    [Fact]
    public void Site_codes_are_sites_not_skus()
    {
        var r = DirectiveParser.Parse("Check risk at BLR-DC", Catalog);
        Assert.Equal("assess", r.Requirements.Intent);
        Assert.Equal(["BLR-DC"], r.Requirements.WarehouseCodes);
        Assert.Empty(r.Requirements.Skus);
    }

    [Fact]
    public void Defaults_and_caps_are_explained()
    {
        var r = DirectiveParser.Parse("Avoid stockouts for 90 days", Catalog);
        Assert.Equal(DirectiveParser.MaxHorizonDays, r.Requirements.HorizonDays);
        Assert.Contains(r.Notes, n => n.Contains("capped"));
        Assert.Contains(r.Notes, n => n.Contains("every site"));
        Assert.Contains(r.Notes, n => n.Contains("every SKU"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("hello there")]
    [InlineData("televisions in Chennai")]
    public void Text_without_an_action_is_not_actionable(string text)
    {
        var r = DirectiveParser.Parse(text, Catalog);
        Assert.False(r.IsActionable);
        Assert.False(string.IsNullOrWhiteSpace(r.Problem));
    }

    [Fact]
    public void Task_graph_rejects_unknown_dependencies_and_retries_only_retryable_failures()
    {
        var d = new Directive(Guid.NewGuid(), "DIR-0001", "Prevent stock-outs", "{}", Guid.NewGuid(), "Test", DateTimeOffset.UtcNow);
        d.AddTask("a", AgentKind.Supervisor, "A", []);
        Assert.Throws<DomainException>(() => d.AddTask("b", AgentKind.Demand, "B", ["missing"]));

        var t = d.AddTask("b", AgentKind.Demand, "B", ["a"], maxAttempts: 2);
        t.Begin();
        Assert.True(t.FailAttempt("timeout", 10));
        Assert.Equal(AgentTaskStatus.Pending, t.Status);
        t.Begin();
        Assert.False(t.FailAttempt("timeout", 10));
        Assert.Equal(AgentTaskStatus.Failed, t.Status);
        Assert.Equal(2, t.Attempts);

        var r = d.AddTask("c", AgentKind.Inventory, "C", ["b"]);
        r.Begin();
        Assert.False(r.FailAttempt("nothing in scope", 1, retryable: false));
        Assert.Equal(1, r.Attempts);
    }
}
