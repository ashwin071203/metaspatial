using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Metaspatial.Application.Intelligence;
using Metaspatial.Contracts.Admin;
using Metaspatial.Contracts.Auth;
using Metaspatial.Contracts.Intelligence;
using Metaspatial.Contracts.MasterData;

namespace Metaspatial.Tests.Api;

/// <summary>
/// The predictive twin: a seeded Monte Carlo over recorded stock and a stored forecast. Reproducible from its seed, and a plan is
/// evaluated on the same random draws as the as-is network, so the difference is the plan's effect.
/// </summary>
public class RiskSimulationTests(IntelligenceFactory app) : IClassFixture<IntelligenceFactory>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static Guid? _forecast;

    private static async Task<T> Read<T>(HttpResponseMessage res, HttpStatusCode expected = HttpStatusCode.OK)
    {
        Assert.True(res.StatusCode == expected, $"{(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        return (await res.Content.ReadFromJsonAsync<T>(Json))!;
    }

    private static Task<HttpResponseMessage> Import(HttpClient c, string path, string csv) =>
        c.PostAsync($"{path}?dryRun=false", new StringContent(csv, Encoding.UTF8, "text/csv"));

    private async Task<HttpClient> Member(HttpClient admin, Guid ws, string roleKey)
    {
        var roles = (await admin.GetFromJsonAsync<List<RoleDto>>($"/api/v1/workspaces/{ws}/admin/roles", Json))!;
        var link = await Read<InvitationLinkDto>(await admin.PostAsJsonAsync($"/api/v1/workspaces/{ws}/admin/invitations",
            new InviteMemberRequest($"{roleKey}-{Guid.NewGuid():N}@acme.test", $"{roleKey} person", roles.Single(r => r.Key == roleKey).Id)));
        var c = app.Client();
        await Read<MeResponse>(await c.PostAsJsonAsync("/api/v1/auth/invitations/accept",
            new AcceptInvitationRequest(link.LinkPath["/invite/".Length..], "Member-Pass-2026!")));
        return c;
    }

    /// <summary>Madurai holds 10 TVs and sells 20 a day; Chennai holds 1,000 and sells 1. A TV supplier has a 3-day lead time.</summary>
    private async Task<(HttpClient Admin, Guid Ws, HttpClient Planner)> SeedAsync()
    {
        var (admin, ws) = await app.AdminAsync();
        var planner = await Member(admin, ws, "planner");
        await Gate.WaitAsync();
        try
        {
            if (_forecast is not null) return (admin, ws, planner);
            var m = $"/api/v1/workspaces/{ws}/master/imports";
            await Read<ImportResultDto>(await Import(admin, $"{m}/categories", "name\nTelevisions\n"));
            await Read<ImportResultDto>(await Import(admin, $"{m}/sites",
                "code,name,city,kind,latitude,longitude,capacity_m3\nCHN-HUB,Chennai Hub,Chennai,Hub,13.08,80.27,5000\nMDU-DC,Madurai DC,Madurai,Regional,9.93,78.12,1500\n"));
            await Read<ImportResultDto>(await Import(admin, $"{m}/products",
                "sku,name,category,unit_cost,unit_price,unit_volume_m3\nTV-55,55in TV,Televisions,100,150,0.2\n"));
            await Read<ImportResultDto>(await Import(admin, $"{m}/suppliers", "code,name,city,categories,lead_time_days\nKNK,Konkan Imports,Mumbai,Televisions,3\n"));
            var ist = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(5.5)).Date;
            var history = new StringBuilder("site_code,sku,date,quantity\n");
            for (var d = 90; d >= 1; d--) history.Append($"CHN-HUB,TV-55,{ist.AddDays(-d):yyyy-MM-dd},1\nMDU-DC,TV-55,{ist.AddDays(-d):yyyy-MM-dd},20\n");
            var inv = $"/api/v1/workspaces/{ws}/inventory/imports";
            Assert.True((await Read<ImportResultDto>(await Import(planner, $"{inv}/sales-history", history.ToString()))).Applied);
            Assert.True((await Read<ImportResultDto>(await Import(planner, $"{inv}/opening-stock", "site_code,sku,quantity\nCHN-HUB,TV-55,1000\nMDU-DC,TV-55,10\n"))).Applied);
            var queued = await Read<ForecastRunDto>(await planner.PostAsJsonAsync($"/api/v1/workspaces/{ws}/intelligence/forecasts", new CreateForecastRequest(14)),
                HttpStatusCode.Accepted);
            var deadline = DateTime.UtcNow.AddSeconds(app.RealMl ? 180 : 30);
            ForecastRunDto run;
            do
            {
                await Task.Delay(150);
                run = await Read<ForecastRunDto>(await planner.GetAsync($"/api/v1/workspaces/{ws}/intelligence/forecasts/{queued.Run.Id}"));
                Assert.True(DateTime.UtcNow < deadline, "forecast did not finish");
            } while (run.Run.Status is "Queued" or "Running");
            Assert.Equal("Completed", run.Run.Status);
            _forecast = run.Run.Id;
            return (admin, ws, planner);
        }
        finally { Gate.Release(); }
    }

    private static string Path(Guid ws) => $"/api/v1/workspaces/{ws}/intelligence/simulations";

    [Fact]
    public async Task Projection_flags_the_short_site_and_is_reproducible_from_its_seed()
    {
        var (_, ws, planner) = await SeedAsync();
        var a = await Read<RiskSimulationDto>(await planner.PostAsJsonAsync(Path(ws), new CreateRiskSimulationRequest(Trials: 400, Seed: 42)), HttpStatusCode.Created);
        Assert.Equal(_forecast, a.ForecastRunId);
        Assert.Equal(14, a.Simulation.HorizonDays);
        Assert.Matches("^[0-9a-f]{64}$", a.InputFingerprint!);
        Assert.Contains(a.Method, m => m.Contains("400 trials, seed 42"));
        Assert.Contains(a.Method, m => m.Contains("fewer than 5")); // no delivery history yet, and it says so

        var dc = a.Positions.Single(p => p.WarehouseCode == "MDU-DC");
        Assert.True(dc.AsIs.StockoutProbability >= 0.99m, $"{dc.AsIs.StockoutProbability}");
        Assert.InRange(dc.AsIs.MedianStockoutDay ?? -1, 0, 1);
        Assert.True(dc.AsIs.ExpectedLostUnits > 200); // ~20 a day for 14 days, less the 10 on hand
        // Margin = expected lost units × (150 − 100); lost units are shown to 0.1, so allow half a step.
        Assert.InRange(dc.AsIs.ExpectedLostMargin, dc.AsIs.ExpectedLostUnits * 50 - 2.5m, dc.AsIs.ExpectedLostUnits * 50 + 2.5m);
        var hub = a.Positions.Single(p => p.WarehouseCode == "CHN-HUB");
        Assert.True(hub.AsIs.StockoutProbability <= 0.01m);
        Assert.Equal(1, a.Simulation.AtRisk);
        Assert.Equal("MDU-DC", a.Sites[0].WarehouseCode);
        Assert.Equal(14, a.Curve.Count);
        Assert.Null(dc.WithPlan);

        var b = await Read<RiskSimulationDto>(await planner.PostAsJsonAsync(Path(ws), new CreateRiskSimulationRequest(Trials: 400, Seed: 42)), HttpStatusCode.Created);
        Assert.Equal(a.InputFingerprint, b.InputFingerprint);
        Assert.Equal(JsonSerializer.Serialize(a.Positions), JsonSerializer.Serialize(b.Positions));
    }

    [Fact]
    public async Task A_plan_is_evaluated_on_the_same_draws_as_the_network_as_is()
    {
        var (_, ws, planner) = await SeedAsync();
        var opt = await Read<OptimizationRunDto>(await planner.PostAsJsonAsync($"/api/v1/workspaces/{ws}/intelligence/optimizations",
            new CreateOptimizationRequest("procurement")), HttpStatusCode.Created);
        Assert.NotEmpty(opt.Plans);

        var asIs = await Read<RiskSimulationDto>(await planner.PostAsJsonAsync(Path(ws), new CreateRiskSimulationRequest(Trials: 300, Seed: 7)), HttpStatusCode.Created);
        var compared = await Read<RiskSimulationDto>(await planner.PostAsJsonAsync(Path(ws),
            new CreateRiskSimulationRequest(Trials: 300, Seed: 7, OptimizationRunId: opt.Run.Id, OptionKey: "optimal")), HttpStatusCode.Created);
        Assert.StartsWith(opt.Run.Number, compared.Simulation.PlanLabel);

        var before = asIs.Positions.Single(p => p.WarehouseCode == "MDU-DC");
        var dc = compared.Positions.Single(p => p.WarehouseCode == "MDU-DC");
        // Same seed, same inputs: the as-is side is identical with or without a plan alongside.
        Assert.Equal(JsonSerializer.Serialize(before.AsIs), JsonSerializer.Serialize(dc.AsIs));
        Assert.NotNull(dc.WithPlan);
        Assert.True(dc.WithPlan!.ExpectedLostUnits < dc.AsIs.ExpectedLostUnits, $"{dc.WithPlan.ExpectedLostUnits} vs {dc.AsIs.ExpectedLostUnits}");
        Assert.True(compared.Simulation.ExpectedLostMarginWithPlan < compared.Simulation.ExpectedLostMargin);
        Assert.Contains(compared.Method, m => m.Contains("common random numbers"));
    }

    [Fact]
    public async Task Invalid_or_unauthorised_requests_are_refused()
    {
        var (admin, ws, planner) = await SeedAsync();
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await planner.PostAsJsonAsync(Path(ws), new CreateRiskSimulationRequest(Trials: 50))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await planner.PostAsJsonAsync(Path(ws), new CreateRiskSimulationRequest(DemandShockPercent: -95))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await planner.PostAsJsonAsync(Path(ws), new CreateRiskSimulationRequest(ProposalId: Guid.NewGuid()))).StatusCode);
        var viewer = await Member(admin, ws, "viewer");
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsJsonAsync(Path(ws), new CreateRiskSimulationRequest())).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await viewer.GetAsync(Path(ws))).StatusCode);
    }

    [Theory]
    [InlineData(0.9, 1.2815516)]
    [InlineData(0.975, 1.9599640)]
    [InlineData(0.5, 0)]
    [InlineData(0.01, -2.3263479)]
    public void Normal_quantile_matches_reference_values(double p, double z) =>
        Assert.Equal(z, RiskSimulationService.NormalQuantile(p), 6);
}
