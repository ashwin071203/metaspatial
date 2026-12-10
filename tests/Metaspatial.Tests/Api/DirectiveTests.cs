using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Metaspatial.Contracts.Auth;
using Metaspatial.Contracts.Directives;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;

namespace Metaspatial.Tests.Api;

[Collection(ApiCollection.Name)]
public class DirectiveTests(ApiFactory api)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private async Task<(HttpClient C, Guid Ws)> As(string email)
    {
        var c = await api.LoginAsync(email);
        var ws = (await c.GetFromJsonAsync<MeResponse>("/api/v1/auth/me", Json))!.Memberships.Single().WorkspaceId;
        return (c, ws);
    }

    private static async Task<DirectiveDetailDto> Submit(HttpClient c, Guid ws, string text)
    {
        var res = await c.PostAsJsonAsync($"/api/v1/workspaces/{ws}/directives", new { text });
        Assert.True(res.StatusCode == HttpStatusCode.Accepted, await res.Content.ReadAsStringAsync());
        Assert.NotNull(res.Headers.Location);
        return (await res.Content.ReadFromJsonAsync<DirectiveDetailDto>(Json))!;
    }

    private static async Task<DirectiveDetailDto> WaitForFinish(HttpClient c, Guid ws, Guid id)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (true)
        {
            var d = (await c.GetFromJsonAsync<DirectiveDetailDto>($"/api/v1/workspaces/{ws}/directives/{id}", Json))!;
            if (d.Directive.Status is "Completed" or "Failed") return d;
            if (DateTime.UtcNow > deadline) throw new TimeoutException($"Directive still {d.Directive.Status}.");
            await Task.Delay(100);
        }
    }

    [Fact]
    public async Task Only_roles_with_directives_submit_can_parse_or_submit_but_viewers_can_read()
    {
        var (planner, ws) = await As("planner@southern.example");
        Assert.Equal(HttpStatusCode.Forbidden,
            (await planner.PostAsJsonAsync($"/api/v1/workspaces/{ws}/directives/parse", new { text = "Prevent stock-outs" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await planner.PostAsJsonAsync($"/api/v1/workspaces/{ws}/directives", new { text = "Prevent stock-outs" })).StatusCode);

        var (viewer, _) = await As("viewer@southern.example");
        Assert.Equal(HttpStatusCode.OK, (await viewer.GetAsync($"/api/v1/workspaces/{ws}/directives")).StatusCode);
    }

    [Fact]
    public async Task Parse_previews_the_interpretation_without_creating_anything()
    {
        var (c, ws) = await As("director@southern.example");
        var before = (await c.GetFromJsonAsync<List<DirectiveSummaryDto>>($"/api/v1/workspaces/{ws}/directives?limit=100", Json))!.Count;
        var res = await c.PostAsJsonAsync($"/api/v1/workspaces/{ws}/directives/parse", new { text = "Protect phones in Kovai for 5 days, ₹1 lakh" });
        var i = (await res.Content.ReadFromJsonAsync<DirectiveInterpretationDto>(Json))!;
        Assert.True(i.IsActionable);
        Assert.Equal(["CBE-DC"], i.Requirements.WarehouseCodes);
        Assert.Equal(5, i.Requirements.HorizonDays);
        Assert.Equal(100_000m, i.Requirements.BudgetInr);
        var after = (await c.GetFromJsonAsync<List<DirectiveSummaryDto>>($"/api/v1/workspaces/{ws}/directives?limit=100", Json))!.Count;
        Assert.Equal(before, after);
    }

    [Fact]
    public async Task Unactionable_text_is_rejected_with_the_reason()
    {
        var (c, ws) = await As("director@southern.example");
        var res = await c.PostAsJsonAsync($"/api/v1/workspaces/{ws}/directives", new { text = "televisions in Chennai" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, res.StatusCode);
        Assert.Contains("action", await res.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Replenish_directive_runs_the_full_graph_and_recommends_a_costed_plan()
    {
        var (c, ws) = await As("director@southern.example");
        var submitted = await Submit(c, ws, "Prevent TV and smartphone stock-outs in Coimbatore over the next 7 days within ₹5 lakh");
        Assert.Matches(@"^DIR-\d{4}$", submitted.Directive.Number);
        Assert.Equal(["scope", "forecast", "projection", "logistics", "procurement", "finance", "plan"], submitted.Tasks.Select(t => t.Key));

        var d = await WaitForFinish(c, ws, submitted.Directive.Id);
        Assert.Equal("Completed", d.Directive.Status);
        Assert.All(d.Tasks, t => Assert.Equal("Succeeded", t.Status));
        Assert.All(d.Tasks, t => Assert.NotNull(t.Output));
        Assert.All(d.Tasks, t => Assert.True(t.Attempts >= 1 && t.DurationMs >= 0));

        var plan = d.Plan!;
        Assert.Equal(d.Directive.Summary, plan.Headline);
        // Coimbatore starts with under 3 days of TV/phone cover, so the projection must flag it.
        Assert.Contains(plan.Risks, r => r.WarehouseCode == "CBE-DC" && r.StockoutDay is not null);
        Assert.Contains(plan.Options, o => o.Key == "baseline" && o.TotalCost == 0);
        Assert.Single(plan.Options, o => o.Recommended);
        Assert.Equal(plan.RecommendedOptionKey, plan.Options.Single(o => o.Recommended).Key);
        var expedite = plan.Options.Single(o => o.Key == "expedite");
        Assert.NotEmpty(expedite.Moves);
        Assert.All(expedite.Moves, m => Assert.Equal("CBE-DC", m.ToCode));
        Assert.True(expedite.LostUnits < plan.Options.Single(o => o.Key == "baseline").LostUnits);
        Assert.All(plan.Options, o => Assert.Equal(o.TotalCost <= 500_000m, o.WithinBudget));
        Assert.Contains(plan.AffectedWarehouseIds, id => expedite.Moves.Any(m => m.ToWarehouseId == id));
    }

    [Fact]
    public async Task Rebalance_skips_procurement_with_a_reason()
    {
        var (c, ws) = await As("director@southern.example");
        var d = await WaitForFinish(c, ws, (await Submit(c, ws, "Rebalance smartphone stock across the DCs")).Directive.Id);
        Assert.Equal("Completed", d.Directive.Status);
        var procurement = d.Tasks.Single(t => t.Key == "procurement");
        Assert.Equal("Skipped", procurement.Status);
        Assert.Contains("no purchasing", procurement.Summary);
        Assert.Equal("Succeeded", d.Tasks.Single(t => t.Key == "finance").Status);
        Assert.DoesNotContain(d.Plan!.Options, o => o.Purchases.Count > 0);
        Assert.All(d.Plan.Options.SelectMany(o => o.Moves), m => Assert.NotEqual("CHN-HUB", m.FromCode));
    }

    [Fact]
    public async Task Assess_runs_a_short_graph_and_reports_risk_only()
    {
        var (c, ws) = await As("director@southern.example");
        var d = await WaitForFinish(c, ws, (await Submit(c, ws, "Assess stock-out risk across the network for 5 days")).Directive.Id);
        Assert.Equal("Completed", d.Directive.Status);
        Assert.Equal(["scope", "forecast", "projection", "plan"], d.Tasks.Select(t => t.Key));
        Assert.Empty(d.Plan!.Options);
        Assert.Null(d.Plan.RecommendedOptionKey);
        Assert.NotEmpty(d.Plan.Risks);
    }

    [Fact]
    public async Task Empty_scope_is_rejected_without_retrying_and_dependents_are_skipped()
    {
        // Northwind stocks only accessories, so a laptop directive has nothing in scope.
        var (c, ws) = await As("director@northwind.example");
        var d = await WaitForFinish(c, ws, (await Submit(c, ws, "Protect laptops for 7 days")).Directive.Id);
        Assert.Equal("Failed", d.Directive.Status);
        Assert.Contains("Nothing in this workspace matches", d.Directive.Error);
        var scope = d.Tasks.Single(t => t.Key == "scope");
        Assert.Equal("Failed", scope.Status);
        Assert.Equal(1, scope.Attempts);
        Assert.All(d.Tasks.Where(t => t.Key != "scope"), t => Assert.Equal("Skipped", t.Status));
        Assert.Null(d.Plan);
    }

    [Fact]
    public async Task Directives_are_isolated_per_workspace_and_progress_is_pushed_to_agent_readers()
    {
        var (c, ws) = await As("director@southern.example");

        var raw = api.CreateClient(new() { HandleCookies = false });
        raw.DefaultRequestHeaders.Add("X-Metaspatial-Client", "tests");
        var login = await raw.PostAsJsonAsync("/api/v1/auth/login", new { email = "viewer@southern.example", password = ApiFactory.DemoPassword });
        login.EnsureSuccessStatusCode();
        var cookie = string.Join("; ", login.Headers.GetValues("Set-Cookie").Select(h => h.Split(';')[0]));
        await using var hub = new HubConnectionBuilder()
            .WithUrl(new Uri(api.Server.BaseAddress, "/api/v1/hubs/workspace"), o =>
            {
                o.HttpMessageHandlerFactory = _ => api.Server.CreateHandler();
                o.Transports = HttpTransportType.LongPolling;
                o.Headers["X-Metaspatial-Client"] = "tests";
                o.Headers["Cookie"] = cookie;
            })
            .Build();
        var seen = new List<DirectiveSummaryDto>();
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        hub.On<DirectiveSummaryDto>("directive", d =>
        {
            lock (seen) seen.Add(d);
            if (d.Status is "Completed" or "Failed") done.TrySetResult();
        });
        await hub.StartAsync();
        await hub.InvokeAsync<bool>("JoinWorkspace", ws);

        var submitted = await Submit(c, ws, "Check smartphone risk in Hyderabad");
        await done.Task.WaitAsync(TimeSpan.FromSeconds(30));
        lock (seen)
        {
            Assert.Contains(seen, s => s.Id == submitted.Directive.Id && s.Status == "Running");
            Assert.Contains(seen, s => s.Id == submitted.Directive.Id && s.Status == "Completed" && s.TasksDone == s.TasksTotal);
        }

        var (outsider, otherWs) = await As("director@northwind.example");
        Assert.Equal(HttpStatusCode.NotFound,
            (await outsider.GetAsync($"/api/v1/workspaces/{otherWs}/directives/{submitted.Directive.Id}")).StatusCode);
        var list = (await outsider.GetFromJsonAsync<List<DirectiveSummaryDto>>($"/api/v1/workspaces/{otherWs}/directives", Json))!;
        Assert.DoesNotContain(list, x => x.Id == submitted.Directive.Id);
    }
}
