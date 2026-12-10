using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Metaspatial.Application.Abstractions;
using Metaspatial.Application.Intelligence;
using Metaspatial.Contracts;
using Metaspatial.Contracts.Admin;
using Metaspatial.Contracts.Auth;
using Metaspatial.Contracts.Intelligence;
using Metaspatial.Contracts.MasterData;
using Metaspatial.Domain.Audit;
using Metaspatial.Domain.Intelligence;
using Metaspatial.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Testcontainers.PostgreSql;

namespace Metaspatial.Tests.Api;

/// <summary>
/// A fresh live installation with an ML service: the scripted double by default, or the real Python service when ML_TEST_URL and
/// ML_TEST_TOKEN are set (e.g. ML_TEST_URL=http://127.0.0.1:8090 with `docker compose up -d ml`).
/// </summary>
public sealed class IntelligenceFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    public const string SetupCode = "TEST-SETUP-CODE";
    public const string AdminEmail = "owner@acme.test";
    public const string AdminPassword = "Owner-Pass-2026!";
    private readonly PostgreSqlContainer _db = new PostgreSqlBuilder("pgvector/pgvector:pg17").Build();
    private readonly SemaphoreSlim _setup = new(1, 1);

    public ScriptedMlService Scripted { get; } = new();
    public ScriptedCopilotWriter Writer { get; } = new();
    public static string? RealUrl => Environment.GetEnvironmentVariable("ML_TEST_URL");
    public bool RealMl => !string.IsNullOrWhiteSpace(RealUrl);

    public async Task InitializeAsync()
    {
        await _db.StartAsync();
        _ = Server;
    }

    public new async Task DisposeAsync()
    {
        await base.DisposeAsync();
        await _db.DisposeAsync();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Metaspatial", _db.GetConnectionString());
        builder.UseSetting("Database:MigrateOnStartup", "true");
        builder.UseSetting("Setup:Code", SetupCode);
        builder.UseSetting("RateLimiting:LoginPerMinute", "1000");
        builder.UseSetting("Simulation:HostEnabled", "false");
        if (RealMl)
        {
            builder.UseSetting("Ml:BaseUrl", RealUrl);
            builder.UseSetting("Ml:InternalToken", Environment.GetEnvironmentVariable("ML_TEST_TOKEN"));
        }
        else builder.ConfigureTestServices(s => s.Replace(ServiceDescriptor.Singleton<IMlService>(Scripted)));
        builder.ConfigureTestServices(s => s.Replace(ServiceDescriptor.Singleton<Metaspatial.Application.Knowledge.ICopilotWriter>(Writer)));
    }

    public HttpClient Client()
    {
        var c = CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        c.DefaultRequestHeaders.Add("X-Metaspatial-Client", "tests");
        return c;
    }

    public async Task<(HttpClient Admin, Guid Workspace)> AdminAsync()
    {
        await _setup.WaitAsync();
        try
        {
            var c = Client();
            var status = await c.GetFromJsonAsync<SystemStatusDto>("/api/v1/system/status");
            if (status!.SetupRequired)
                (await c.PostAsJsonAsync("/api/v1/system/setup", new SetupRequest(SetupCode, "Acme Distribution", "Main network", "Olivia Owner",
                    AdminEmail, AdminPassword))).EnsureSuccessStatusCode();
            else
                (await c.PostAsJsonAsync("/api/v1/auth/login", new { email = AdminEmail, password = AdminPassword })).EnsureSuccessStatusCode();
            var me = await c.GetFromJsonAsync<MeResponse>("/api/v1/auth/me", new JsonSerializerOptions(JsonSerializerDefaults.Web));
            return (c, me!.Memberships.Single().WorkspaceId);
        }
        finally { _setup.Release(); }
    }
}

/// <summary>
/// Demand intelligence on recorded data: master data and sales history imported by CSV, a forecast queued and run in the background,
/// stored with its inputs, model, accuracy, intervals and the stock-out risk and replenishment it implies.
/// </summary>
public class DemandIntelligenceTests(IntelligenceFactory app) : IClassFixture<IntelligenceFactory>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly SemaphoreSlim Seeded = new(1, 1);
    private static bool _seeded;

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
        var email = $"{roleKey}-{Guid.NewGuid():N}@acme.test";
        var link = await Read<InvitationLinkDto>(await admin.PostAsJsonAsync($"/api/v1/workspaces/{ws}/admin/invitations",
            new InviteMemberRequest(email, $"{roleKey} person", roles.Single(r => r.Key == roleKey).Id)));
        var c = app.Client();
        await Read<MeResponse>(await c.PostAsJsonAsync("/api/v1/auth/invitations/accept",
            new AcceptInvitationRequest(link.LinkPath["/invite/".Length..], "Member-Pass-2026!")));
        return c;
    }

    /// <summary>Two sites; TV-55 with 90 days of sales history at the hub; PH-1 with only 20 days; a supplier for TVs with a 5-day lead time.</summary>
    private async Task<(HttpClient Admin, Guid Ws, HttpClient Planner)> SeedAsync()
    {
        var (admin, ws) = await app.AdminAsync();
        var planner = await Member(admin, ws, "planner");
        await Seeded.WaitAsync();
        try
        {
            if (_seeded) return (admin, ws, planner);
            var m = $"/api/v1/workspaces/{ws}/master/imports";
            await Read<ImportResultDto>(await Import(admin, $"{m}/categories", "name\nTelevisions\nPhones\n"));
            await Read<ImportResultDto>(await Import(admin, $"{m}/sites",
                "code,name,city,kind,latitude,longitude,capacity_m3\nCHN-HUB,Chennai Hub,Chennai,Hub,13.08,80.27,5000\nMDU-DC,Madurai DC,Madurai,Regional,9.93,78.12,1500\n"));
            await Read<ImportResultDto>(await Import(admin, $"{m}/products",
                "sku,name,category,unit_cost,unit_price,unit_volume_m3\nTV-55,55in TV,Televisions,100,150,0.2\nPH-1,Phone,Phones,50,80,0.01\n"));
            await Read<ImportResultDto>(await Import(admin, $"{m}/suppliers", "code,name,city,categories,lead_time_days\nKNK,Konkan Imports,Mumbai,Televisions,5\n"));

            var inv = $"/api/v1/workspaces/{ws}/inventory/imports";
            var ist = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(5.5)).Date;
            var history = new StringBuilder("site_code,sku,date,quantity\n");
            for (var d = 90; d >= 1; d--) history.Append($"CHN-HUB,TV-55,{ist.AddDays(-d):yyyy-MM-dd},{(ist.AddDays(-d).DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday ? 30 : 20)}\n");
            for (var d = 20; d >= 1; d--) history.Append($"CHN-HUB,PH-1,{ist.AddDays(-d):yyyy-MM-dd},4\n");
            Assert.True((await Read<ImportResultDto>(await Import(planner, $"{inv}/sales-history", history.ToString()))).Applied);
            Assert.True((await Read<ImportResultDto>(await Import(planner, $"{inv}/opening-stock",
                "site_code,sku,quantity\nCHN-HUB,TV-55,100\nMDU-DC,TV-55,30\n"))).Applied);
            _seeded = true;
            return (admin, ws, planner);
        }
        finally { Seeded.Release(); }
    }

    private async Task<ForecastRunDto> WaitAsync(HttpClient c, Guid ws, Guid id)
    {
        var deadline = DateTime.UtcNow.AddSeconds(app.RealMl ? 180 : 30);
        while (true)
        {
            var run = await Read<ForecastRunDto>(await c.GetAsync($"/api/v1/workspaces/{ws}/intelligence/forecasts/{id}"));
            if (run.Run.Status is "Completed" or "Failed") return run;
            Assert.True(DateTime.UtcNow < deadline, $"Forecast {run.Run.Number} still {run.Run.Status}");
            await Task.Delay(150);
        }
    }

    [Fact]
    public async Task Forecast_from_imported_history_is_stored_with_inputs_accuracy_risk_and_replenishment()
    {
        var (_, ws, planner) = await SeedAsync();
        var queued = await Read<ForecastRunDto>(await planner.PostAsJsonAsync($"/api/v1/workspaces/{ws}/intelligence/forecasts",
            new CreateForecastRequest(14)), HttpStatusCode.Accepted);
        Assert.Equal("Queued", queued.Run.Status);

        var run = await WaitAsync(planner, ws, queued.Run.Id);
        Assert.True(run.Run.Status == "Completed", run.Run.Error);
        var yesterday = DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(5.5)).Date).AddDays(-1);
        Assert.Equal(yesterday, run.HistoryTo);
        Assert.Equal(yesterday.AddDays(1), run.FirstForecastDay);
        Assert.Equal(yesterday.AddDays(-89), run.HistoryFrom);
        Assert.Matches("^[0-9a-f]{64}$", run.InputFingerprint!);
        Assert.NotNull(run.ModelVersion);
        Assert.Equal(3, run.Run.PositionsInScope);

        // Only TV-55 at the hub has enough history. The others are skipped, each with its reason.
        var row = Assert.Single(run.Series);
        Assert.Equal(("CHN-HUB", "TV-55"), (row.WarehouseCode, row.Sku));
        Assert.Contains(run.Skipped, s => s.Sku == "PH-1" && s.Reason.Contains("28"));
        Assert.Contains(run.Skipped, s => s.Sku == "TV-55" && s.WarehouseCode == "MDU-DC" && s.Reason.Contains("No recorded history"));

        var detail = await Read<ForecastSeriesDetailDto>(await planner.GetAsync($"/api/v1/workspaces/{ws}/intelligence/forecasts/{run.Run.Id}/series/{row.Id}"));
        Assert.Equal(14, detail.Forecast.Count);
        Assert.Equal(run.FirstForecastDay, detail.Forecast[0].Day);
        Assert.All(detail.Forecast, p => Assert.True(p.Predicted >= 0));
        Assert.NotEmpty(detail.Scores);
        Assert.Contains(detail.Scores, s => s.Selected);
        Assert.NotEmpty(detail.Backtest);
        Assert.All(detail.Backtest, p => Assert.True(p.Day <= yesterday && p.Actual is 20 or 30, $"{p.Day}: {p.Actual}"));
        // The chart's history is the recorded sales.
        Assert.All(detail.History, h => Assert.Equal(h.Day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday ? 30 : 20, h.Units));

        // Stock-out day and recommended order follow from the stored forecast, the stock position and the supplier's lead time.
        var points = detail.Forecast.Select(p => p.Predicted).ToList();
        int? expectedStockout = null;
        decimal stock = 100;
        for (var d = 0; d < points.Count; d++) { stock -= points[d]; if (stock < 0) { expectedStockout = d; break; } }
        Assert.Equal(expectedStockout, row.StockoutDay);
        Assert.Equal(5, detail.LeadTimeDays);
        var expectedOrder = (int)Math.Ceiling(points.Take(12).Sum() - 100); // points are rounded to 2 dp in the API, so allow one unit
        Assert.InRange(row.RecommendedOrderUnits, expectedOrder - 1, expectedOrder + 1);
        Assert.Equal(100, row.Available);
        Assert.Contains("lead time", detail.ReplenishmentBasis);

        var eval = await Read<ForecastEvaluationDto>(await planner.GetAsync($"/api/v1/workspaces/{ws}/intelligence/forecasts/{run.Run.Id}/evaluation"));
        Assert.Equal(1, eval.ComparedPositions);
        Assert.Contains(eval.Models, m => m.Model == "moving_average");
        Assert.Contains(eval.Definitions, d => d.Contains("MAPE is not reported"));

        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.True(await db.ModelVersions.AnyAsync(m => m.Kind == "forecast" && m.Version == run.ModelVersion));

        if (!app.RealMl)
        {
            // The double forecasts the trailing 28-day mean, so the numbers are exact here.
            var request = app.Scripted.Requests.Last();
            var sent = Assert.Single(request.Series, s => s.Values.Count == 90);
            Assert.Equal(90, sent.Values.Count);
            Assert.Equal(14, request.HorizonDays);
        }
    }

    [Fact]
    public async Task Model_comparison_run_uses_one_model_everywhere()
    {
        var (_, ws, planner) = await SeedAsync();
        var queued = await Read<ForecastRunDto>(await planner.PostAsJsonAsync($"/api/v1/workspaces/{ws}/intelligence/forecasts",
            new CreateForecastRequest(7, Model: "seasonal_naive")), HttpStatusCode.Accepted);
        var run = await WaitAsync(planner, ws, queued.Run.Id);
        Assert.Equal("Completed", run.Run.Status);
        Assert.Equal("seasonal_naive", run.Run.ForcedModel);
        if (app.RealMl) Assert.All(run.Series, s => Assert.Equal("seasonal_naive", s.Model));
        else Assert.Equal("seasonal_naive", app.Scripted.Requests.Last().ForceModel);
    }

    [Fact]
    public async Task Viewer_reads_but_cannot_run_and_admin_without_intelligence_read_is_refused()
    {
        var (admin, ws, _) = await SeedAsync();
        var viewer = await Member(admin, ws, "viewer");
        var path = $"/api/v1/workspaces/{ws}/intelligence/forecasts";
        Assert.Equal(HttpStatusCode.OK, (await viewer.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsJsonAsync(path, new CreateForecastRequest(7))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync(path)).StatusCode);
    }

    [Fact]
    public async Task Invalid_requests_are_rejected_before_anything_is_queued()
    {
        var (_, ws, planner) = await SeedAsync();
        var path = $"/api/v1/workspaces/{ws}/intelligence/forecasts";
        var before = (await Read<PagedResult<ForecastRunSummaryDto>>(await planner.GetAsync(path))).Total;
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await planner.PostAsJsonAsync(path, new CreateForecastRequest(10))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await planner.PostAsJsonAsync(path, new CreateForecastRequest(7, ProductId: Guid.NewGuid()))).StatusCode);
        Assert.Equal(before, (await Read<PagedResult<ForecastRunSummaryDto>>(await planner.GetAsync(path))).Total);
    }

    [Fact]
    public async Task A_failing_ml_service_fails_the_run_with_the_reason_instead_of_dropping_it()
    {
        if (app.RealMl) return; // needs the scripted double to fail on demand
        var (_, ws, planner) = await SeedAsync();
        app.Scripted.FailNext = true;
        var queued = await Read<ForecastRunDto>(await planner.PostAsJsonAsync($"/api/v1/workspaces/{ws}/intelligence/forecasts",
            new CreateForecastRequest(7)), HttpStatusCode.Accepted);
        var run = await WaitAsync(planner, ws, queued.Run.Id);
        Assert.Equal("Failed", run.Run.Status);
        Assert.Contains("not reachable", run.Run.Error);
        var audit = await planner.GetAsync($"/api/v1/workspaces/{ws}/audit");
        Assert.Equal(HttpStatusCode.Forbidden, audit.StatusCode); // planners cannot read audit; the record is checked below
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.True(await db.AuditEvents.IgnoreQueryFilters().AnyAsync(a => a.Action == "forecast.run" && a.ResourceId == queued.Run.Id.ToString()
                                                                         && a.Outcome == AuditOutcome.Failed));
    }

    [Fact]
    public async Task Runs_interrupted_by_a_restart_are_failed_and_queued_ones_are_requeued()
    {
        var (_, ws, _) = await SeedAsync();
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var running = new ForecastRun(ws, "FCR-9001", 7, 0.8m, null, null, null, null, Guid.NewGuid(), "x", DateTimeOffset.UtcNow);
        running.Start(DateTimeOffset.UtcNow);
        var queued = new ForecastRun(ws, "FCR-9002", 7, 0.8m, null, null, null, null, Guid.NewGuid(), "x", DateTimeOffset.UtcNow);
        db.ForecastRuns.AddRange(running, queued);
        await db.SaveChangesAsync();

        var requeue = await ForecastService.RecoverAsync(db, DateTimeOffset.UtcNow, CancellationToken.None);
        Assert.Contains((ws, queued.Id), requeue);
        db.ChangeTracker.Clear();
        var failed = await db.ForecastRuns.IgnoreQueryFilters().SingleAsync(r => r.Id == running.Id);
        Assert.Equal(RunStatus.Failed, failed.Status);
        Assert.Contains("restart", failed.Error);
        // Leave the queued one failed too, so it does not linger for other tests.
        var q = await db.ForecastRuns.IgnoreQueryFilters().SingleAsync(r => r.Id == queued.Id);
        q.Start(DateTimeOffset.UtcNow);
        q.Fail(DateTimeOffset.UtcNow, "test cleanup");
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task New_permissions_are_part_of_the_role_templates_for_a_new_installation()
    {
        var (admin, ws, _) = await SeedAsync();
        var roles = (await admin.GetFromJsonAsync<List<RoleDto>>($"/api/v1/workspaces/{ws}/admin/roles", Json))!;
        Assert.Contains("intelligence.run", roles.Single(r => r.Key == "planner").Permissions);
        Assert.Contains("intelligence.read", roles.Single(r => r.Key == "viewer").Permissions);
        Assert.DoesNotContain("intelligence.run", roles.Single(r => r.Key == "viewer").Permissions);
        Assert.DoesNotContain("intelligence.read", roles.Single(r => r.Key == "admin").Permissions);
    }
}
