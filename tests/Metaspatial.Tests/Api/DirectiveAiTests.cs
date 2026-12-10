using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Metaspatial.Application.Directives;
using Metaspatial.Contracts.Admin;
using Metaspatial.Contracts.Auth;
using Metaspatial.Contracts;
using Metaspatial.Contracts.Directives;

namespace Metaspatial.Tests.Api;

/// <summary>The AI reading path, end to end through the API, with a scripted stand-in for the model.</summary>
[Collection(ApiCollection.Name)]
public class DirectiveAiTests(ApiFactory api)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private async Task<(HttpClient C, Guid Ws)> As(string email)
    {
        var c = await api.LoginAsync(email);
        var ws = (await c.GetFromJsonAsync<MeResponse>("/api/v1/auth/me", Json))!.Memberships.Single().WorkspaceId;
        return (c, ws);
    }

    private static async Task<DirectiveInterpretationDto> Interpret(HttpClient c, Guid ws, string text)
    {
        var res = await c.PostAsJsonAsync($"/api/v1/workspaces/{ws}/directives/interpret", new { text });
        Assert.True(res.StatusCode == HttpStatusCode.OK, await res.Content.ReadAsStringAsync());
        return (await res.Content.ReadFromJsonAsync<DirectiveInterpretationDto>(Json))!;
    }

    [Fact]
    public async Task Status_reports_whether_ai_is_configured()
    {
        var (c, ws) = await As("director@southern.example");
        api.Assistant.Reset(enabled: false);
        var off = await c.GetFromJsonAsync<AssistantStatusDto>($"/api/v1/workspaces/{ws}/directives/assistant", Json);
        Assert.False(off!.Enabled);

        api.Assistant.Reset();
        var on = await c.GetFromJsonAsync<AssistantStatusDto>($"/api/v1/workspaces/{ws}/directives/assistant", Json);
        Assert.True(on!.Enabled);
        Assert.Equal("fake-model", on.Model);
    }

    [Fact]
    public async Task Ai_reading_is_validated_against_the_workspace_catalogue()
    {
        var (c, ws) = await As("director@southern.example");
        api.Assistant.Reset();
        api.Assistant.Respond = _ => FakeDirectiveAssistant.Draft("replenish",
            sites: ["CBE-DC", "MARS-01"], categories: ["Smartphones", "Hovercraft"], horizon: 90,
            evidence: [new("site", "Kovai", "Coimbatore Regional DC"), new("budget", "₹9 crore", "invented")]);

        var text = "Our Kovai shelves can't run dry on phones this festive month";
        var r = await Interpret(c, ws, text);

        Assert.Equal("ai", r.Source);
        Assert.Equal("fake-model", r.Model);
        Assert.True(r.IsActionable);
        Assert.Equal(["CBE-DC"], r.Requirements.WarehouseCodes);
        Assert.Equal(["Smartphones"], r.Requirements.Categories);
        Assert.Equal(DirectiveParser.MaxHorizonDays, r.Requirements.HorizonDays);
        Assert.Single(r.Tokens); // the budget "quote" is not in the text, so it is dropped
        Assert.Contains(r.Notes, n => n.Contains("MARS-01"));
        // The model saw this workspace's catalogue.
        Assert.Contains(api.Assistant.LastRequest!.Catalog.Sites, s => s.Code == "CBE-DC");
    }

    [Fact]
    public async Task Submitting_with_ai_reuses_the_previewed_reading_and_audits_its_source()
    {
        var (c, ws) = await As("director@southern.example");
        api.Assistant.Reset();
        api.Assistant.Respond = _ => FakeDirectiveAssistant.Draft("surge", sites: ["CHN-HUB"], categories: ["Laptops"], horizon: 5, surge: 40);

        var text = "Chennai hub: laptop orders will jump about 40% this week, get ahead of it";
        await Interpret(c, ws, text);
        var res = await c.PostAsJsonAsync($"/api/v1/workspaces/{ws}/directives", new { text, useAi = true });
        Assert.True(res.StatusCode == HttpStatusCode.Accepted, await res.Content.ReadAsStringAsync());
        var d = (await res.Content.ReadFromJsonAsync<DirectiveDetailDto>(Json))!;

        Assert.Equal(1, api.Assistant.Calls); // preview and submit share one model call
        Assert.Equal("ai", d.Interpretation.Source);
        Assert.Equal("surge", d.Interpretation.Requirements.Intent);
        Assert.Equal(40m, d.Interpretation.Requirements.DemandSurgePercent);

        var (admin, _) = await As("admin@southern.example");
        var audit = await admin.GetFromJsonAsync<PagedResult<AuditEventDto>>($"/api/v1/workspaces/{ws}/audit?action=directive.submit", Json);
        Assert.Contains(audit!.Items, a => a.ResourceId == d.Directive.Id.ToString() && a.After!.Replace(" ", "").Contains("\"source\":\"ai\"") && a.After.Contains("fake-model"));
    }

    [Fact]
    public async Task Model_failure_falls_back_to_the_built_in_reading_with_the_reason()
    {
        var (c, ws) = await As("director@southern.example");
        api.Assistant.Reset();
        api.Assistant.Respond = _ => throw new AssistantUnavailableException("the AI service is busy, try again shortly");

        var r = await Interpret(c, ws, "Prevent TV stock-outs in Coimbatore over the next 10 days");
        Assert.Equal("rules", r.Source);
        Assert.True(r.IsActionable);
        Assert.Equal(["CBE-DC"], r.Requirements.WarehouseCodes);
        Assert.Contains(r.Notes, n => n.Contains("busy"));
    }

    [Fact]
    public async Task Without_ai_configured_interpret_returns_the_built_in_reading()
    {
        var (c, ws) = await As("director@southern.example");
        api.Assistant.Reset(enabled: false);
        var r = await Interpret(c, ws, "Rebalance phones between Chennai and Bengaluru");
        Assert.Equal("rules", r.Source);
        Assert.Contains(r.Notes, n => n.Contains("not configured"));
        Assert.Equal(0, api.Assistant.Calls);
    }

    [Fact]
    public async Task A_reading_the_model_cannot_act_on_is_rejected_on_submit()
    {
        var (c, ws) = await As("director@southern.example");
        api.Assistant.Reset();
        api.Assistant.Respond = _ => FakeDirectiveAssistant.Draft(null, actionable: false, problem: "This reads as a question, not an instruction.");

        var text = "What is the weather in Chennai?";
        var r = await Interpret(c, ws, text);
        Assert.False(r.IsActionable);
        Assert.Equal("This reads as a question, not an instruction.", r.Problem);

        var res = await c.PostAsJsonAsync($"/api/v1/workspaces/{ws}/directives", new { text, useAi = true });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, res.StatusCode);
    }

    [Fact]
    public async Task Roles_without_directive_submit_cannot_use_the_model()
    {
        api.Assistant.Reset();
        api.Assistant.Respond = _ => FakeDirectiveAssistant.Draft("assess");
        var (viewer, ws) = await As("viewer@southern.example");
        Assert.Equal(HttpStatusCode.Forbidden,
            (await viewer.PostAsJsonAsync($"/api/v1/workspaces/{ws}/directives/interpret", new { text = "Assess risk everywhere" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.GetAsync($"/api/v1/workspaces/{ws}/directives/assistant")).StatusCode);
        Assert.Equal(0, api.Assistant.Calls);
    }
}
