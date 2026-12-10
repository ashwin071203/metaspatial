using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Metaspatial.Contracts;
using Metaspatial.Contracts.Admin;
using Metaspatial.Contracts.Auth;
using Metaspatial.Contracts.Governance;
using Metaspatial.Contracts.Intelligence;
using Metaspatial.Contracts.MasterData;
using Metaspatial.Contracts.Proposals;
using Metaspatial.Domain.Audit;
using Metaspatial.Domain.Common;
using Metaspatial.Domain.Intelligence;
using Metaspatial.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Metaspatial.Tests.Api;

/// <summary>
/// Optimisation on recorded data and a stored forecast: transfers and procurement plans go through approvals unchanged
/// (segregation of duties, limits, re-validation at execution); logistics is advisory; optimality is only claimed when proven.
/// </summary>
public class OptimizationTests(IntelligenceFactory app) : IClassFixture<IntelligenceFactory>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static (Guid Ws, Guid Forecast)? _seed;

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

    /// <summary>
    /// The hub holds 1,000 TVs and sells 1 a day; the Madurai DC holds 10 and sells 20 a day. Two 32 m³ trucks wait at the hub on a
    /// 120 km lane. A supplier carries TVs with a 3-day lead time. A completed 14-day forecast supplies the demand.
    /// </summary>
    private async Task<(HttpClient Admin, Guid Ws, HttpClient Planner, Guid Forecast)> SeedAsync()
    {
        var (admin, ws) = await app.AdminAsync();
        var planner = await Member(admin, ws, "planner");
        await Gate.WaitAsync();
        try
        {
            if (_seed is { } s) return (admin, ws, planner, s.Forecast);
            var m = $"/api/v1/workspaces/{ws}/master/imports";
            await Read<ImportResultDto>(await Import(admin, $"{m}/categories", "name\nTelevisions\n"));
            await Read<ImportResultDto>(await Import(admin, $"{m}/sites",
                "code,name,city,kind,latitude,longitude,capacity_m3\nCHN-HUB,Chennai Hub,Chennai,Hub,13.08,80.27,5000\nMDU-DC,Madurai DC,Madurai,Regional,9.93,78.12,1500\n"));
            await Read<ImportResultDto>(await Import(admin, $"{m}/products",
                "sku,name,category,unit_cost,unit_price,unit_volume_m3\nTV-55,55in TV,Televisions,100,150,0.2\n"));
            await Read<ImportResultDto>(await Import(admin, $"{m}/lanes",
                "origin_code,destination_code,distance_km,transit_hours\nMDU-DC,CHN-HUB,120,3\n")); // stored Madurai → Chennai; used in reverse
            await Read<ImportResultDto>(await Import(admin, $"{m}/vehicles",
                "registration,capacity_m3,payload_kg,cost_per_km,home_site_code\nTN01AA1111,32,7000,20,CHN-HUB\nTN01AA2222,32,7000,20,CHN-HUB\n"));
            await Read<ImportResultDto>(await Import(admin, $"{m}/suppliers", "code,name,city,categories,lead_time_days\nKNK,Konkan Imports,Mumbai,Televisions,3\n"));

            var inv = $"/api/v1/workspaces/{ws}/inventory/imports";
            var ist = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(5.5)).Date;
            var history = new StringBuilder("site_code,sku,date,quantity\n");
            for (var d = 90; d >= 1; d--) history.Append($"CHN-HUB,TV-55,{ist.AddDays(-d):yyyy-MM-dd},1\nMDU-DC,TV-55,{ist.AddDays(-d):yyyy-MM-dd},20\n");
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
            Assert.True(run.Run.Status == "Completed", run.Run.Error);
            _seed = (ws, run.Run.Id);
            return (admin, ws, planner, run.Run.Id);
        }
        finally { Gate.Release(); }
    }

    private static string Path(Guid ws) => $"/api/v1/workspaces/{ws}/intelligence/optimizations";

    [Fact]
    public async Task Transfer_plan_is_stored_with_proof_status_goes_through_approvals_and_its_shipments_can_be_assigned()
    {
        var (admin, ws, planner, forecast) = await SeedAsync();
        var run = await Read<OptimizationRunDto>(await planner.PostAsJsonAsync(Path(ws), new CreateOptimizationRequest("transfers")), HttpStatusCode.Created);

        Assert.Equal("Completed", run.Run.Status);
        Assert.Equal(forecast, run.Run.ForecastRunId);
        Assert.Matches("^[0-9a-f]{64}$", run.InputFingerprint!);
        Assert.Contains("free trucks", run.InputSummary);
        Assert.Equal("OPTIMAL", run.Run.SolverStatus);
        Assert.True(run.Run.ProvenOptimal);
        var plan = Assert.Single(run.Plans, p => p.Key == "optimal");
        var move = Assert.Single(plan.Moves);
        Assert.Equal(("CHN-HUB", "MDU-DC"), (move.FromCode, move.ToCode)); // the lane is stored the other way round
        Assert.True(move.Units > 0);
        Assert.True(run.Proposable);

        if (!app.RealMl)
        {
            var sent = app.Scripted.Optimisations.Last(o => o.Kind == "transfers").Request;
            Assert.Equal(2, sent.GetProperty("lanes").GetArrayLength()); // both directions
            Assert.Equal(2, sent.GetProperty("vehicles").GetArrayLength());
            Assert.Equal(14, sent.GetProperty("horizon_days").GetInt32());
        }

        // Propose → it appears in approvals as an optimisation proposal; the proposer cannot approve it.
        var proposal = await Read<ProposalDetailDto>(await planner.PostAsJsonAsync($"{Path(ws)}/{run.Run.Id}/proposals",
            new CreateProposalRequest("optimal", "Rebalance before the weekend")), HttpStatusCode.Created);
        Assert.Equal("Optimization", proposal.Proposal.Source);
        Assert.Null(proposal.Proposal.DirectiveId);
        Assert.Equal(run.Run.Number, proposal.Proposal.DirectiveNumber);
        Assert.Equal("Pending", proposal.Proposal.Status);
        Assert.Equal(HttpStatusCode.Conflict, (await planner.PostAsJsonAsync($"{Path(ws)}/{run.Run.Id}/proposals", new CreateProposalRequest("optimal", null))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await planner.PostAsJsonAsync($"/api/v1/workspaces/{ws}/proposals/{proposal.Proposal.Id}/approve",
            new DecisionRequest(null))).StatusCode); // planners do not hold approvals.decide

        var director = await Member(admin, ws, "director");
        var approved = await Read<ProposalDetailDto>(await director.PostAsJsonAsync($"/api/v1/workspaces/{ws}/proposals/{proposal.Proposal.Id}/approve",
            new DecisionRequest("OK")));
        Assert.Equal("Executed", approved.Proposal.Status);
        Assert.NotEmpty(approved.Execution!.Shipments);
        Assert.All(approved.Execution.Shipments, s => Assert.Equal(("CHN-HUB", "MDU-DC"), (s.FromCode, s.ToCode)));
        Assert.Equal(move.Units, approved.Execution.Shipments.Sum(s => s.Units));

        var after = await Read<OptimizationRunDto>(await planner.GetAsync($"{Path(ws)}/{run.Run.Id}"));
        Assert.Equal("Executed", Assert.Single(after.Proposals).Status);

        // The execution created planned shipments; truck assignment for them is advisory and cannot be proposed.
        var logistics = await Read<OptimizationRunDto>(await planner.PostAsJsonAsync(Path(ws), new CreateOptimizationRequest("logistics")), HttpStatusCode.Created);
        Assert.Equal("Completed", logistics.Run.Status);
        Assert.Null(logistics.Run.ForecastRunId);
        Assert.False(logistics.Proposable);
        Assert.Contains("advisory", logistics.ProposableNote);
        Assert.Empty(logistics.Plans);
        Assert.NotEmpty(logistics.Trips);
        Assert.All(logistics.Trips, t => Assert.All(t.Shipments, n => Assert.StartsWith("SHP-", n)));
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await planner.PostAsJsonAsync($"{Path(ws)}/{logistics.Run.Id}/proposals", new CreateProposalRequest("optimal", null))).StatusCode);
    }

    [Fact]
    public async Task Procurement_plan_that_is_not_proven_optimal_says_so_and_executes_with_the_chosen_supplier()
    {
        var (admin, ws, planner, _) = await SeedAsync();
        var run = await Read<OptimizationRunDto>(await planner.PostAsJsonAsync(Path(ws), new CreateOptimizationRequest("procurement", Budget: 1_000_000)),
            HttpStatusCode.Created);
        Assert.Equal("Completed", run.Run.Status);
        Assert.Contains("budget ₹", run.InputSummary);
        var plan = Assert.Single(run.Plans, p => p.Key == "optimal");
        var purchase = Assert.Single(plan.Purchases);
        Assert.Equal(("MDU-DC", "TV-55", "KNK"), (purchase.WarehouseCode, purchase.Sku, purchase.SupplierCode));
        if (!app.RealMl)
        {
            Assert.Equal("FEASIBLE", run.Run.SolverStatus);
            Assert.False(run.Run.ProvenOptimal);
            Assert.Contains(plan.Caveats, c => c.StartsWith("Not proven optimal"));
        }
        else Assert.Equal(run.Run.SolverStatus == "OPTIMAL", run.Run.ProvenOptimal);

        var proposal = await Read<ProposalDetailDto>(await planner.PostAsJsonAsync($"{Path(ws)}/{run.Run.Id}/proposals", new CreateProposalRequest("optimal", null)),
            HttpStatusCode.Created);
        // Governance: the lineage traces the plan from the forecast through the solver to the approval, and the simulation run on it.
        await Read<RiskSimulationDto>(await planner.PostAsJsonAsync($"/api/v1/workspaces/{ws}/intelligence/simulations",
            new CreateRiskSimulationRequest(ProposalId: proposal.Proposal.Id, Trials: 200, Seed: 7)), HttpStatusCode.Created);
        var lineage = await Read<DecisionLineageDto>(await planner.GetAsync($"/api/v1/workspaces/{ws}/proposals/{proposal.Proposal.Id}/lineage"));
        Assert.Equal(["Predict", "Optimize", "Simulate", "Explain", "Validate", "Approve", "Execute"], lineage.Steps.Select(x => x.Stage));
        Assert.Equal(("done", run.Run.ForecastRunId), (lineage.Steps[0].Status, lineage.Steps[0].ReferenceId));
        Assert.Equal(run.Run.Number, lineage.Steps[1].Reference);
        Assert.Contains(app.RealMl && run.Run.ProvenOptimal ? "proven optimal" : "not proven optimal", lineage.Steps[1].Detail);
        Assert.Equal("done", lineage.Steps[2].Status);
        Assert.Equal(["pending", "pending", "pending"], lineage.Steps.Skip(4).Select(x => x.Status));
        var director = await Member(admin, ws, "director");
        var approved = await Read<ProposalDetailDto>(await director.PostAsJsonAsync($"/api/v1/workspaces/{ws}/proposals/{proposal.Proposal.Id}/approve",
            new DecisionRequest(null)));
        Assert.Equal("Executed", approved.Proposal.Status);
        var order = Assert.Single(approved.Execution!.Orders);
        var after = await Read<DecisionLineageDto>(await planner.GetAsync($"/api/v1/workspaces/{ws}/proposals/{proposal.Proposal.Id}/lineage"));
        Assert.Equal(["done", "done", "done"], after.Steps.Skip(4).Select(x => x.Status));
        Assert.StartsWith("Approved by", after.Steps[5].Title);
        var models = await Read<List<ModelVersionDto>>(await planner.GetAsync($"/api/v1/workspaces/{ws}/intelligence/models"));
        Assert.Contains(models, m => m.Key == "ortools-cpsat-procurement" && m.Kind == "optimizer");
        Assert.Contains(models, m => m.Key == "monte-carlo-risk" && m.Kind == "simulation");
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var stored = await db.SupplierOrders.IgnoreQueryFilters().SingleAsync(o => o.Id == order.Id);
        Assert.Equal(purchase.SupplierId, stored.SupplierId);
        Assert.Equal(proposal.Proposal.Id, stored.ProposalId);
    }

    [Fact]
    public async Task Viewers_read_but_cannot_run_and_admins_without_intelligence_read_are_refused()
    {
        var (admin, ws, _, _) = await SeedAsync();
        var viewer = await Member(admin, ws, "viewer");
        Assert.Equal(HttpStatusCode.OK, (await viewer.GetAsync(Path(ws))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsJsonAsync(Path(ws), new CreateOptimizationRequest("transfers"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync(Path(ws))).StatusCode);
    }

    [Fact]
    public async Task Invalid_requests_are_rejected_and_nothing_is_recorded()
    {
        var (_, ws, planner, _) = await SeedAsync();
        var before = (await Read<PagedResult<OptimizationRunSummaryDto>>(await planner.GetAsync(Path(ws)))).Total;
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await planner.PostAsJsonAsync(Path(ws), new CreateOptimizationRequest("routing"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await planner.PostAsJsonAsync(Path(ws), new CreateOptimizationRequest("transfers", ForecastRunId: Guid.NewGuid()))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await planner.PostAsJsonAsync(Path(ws), new CreateOptimizationRequest("transfers", TimeLimitSeconds: 600))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await planner.PostAsJsonAsync(Path(ws), new CreateOptimizationRequest("procurement",
            SupplierTerms: [new SupplierTermsDto(Guid.NewGuid(), 10)]))).StatusCode);
        Assert.Equal(before, (await Read<PagedResult<OptimizationRunSummaryDto>>(await planner.GetAsync(Path(ws)))).Total);
    }

    [Fact]
    public async Task An_unreachable_ml_service_returns_503_and_the_failed_run_is_recorded_and_audited()
    {
        if (app.RealMl) return;
        var (_, ws, planner, _) = await SeedAsync();
        app.Scripted.FailNext = true;
        var res = await planner.PostAsJsonAsync(Path(ws), new CreateOptimizationRequest("transfers"));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, res.StatusCode);
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var failed = await db.OptimizationRuns.IgnoreQueryFilters().Where(r => r.WorkspaceId == ws).OrderByDescending(r => r.CreatedAt).FirstAsync();
        Assert.Equal(RunStatus.Failed, failed.Status);
        Assert.Contains("not reachable", failed.Error);
        Assert.NotNull(failed.InputFingerprint);
        Assert.True(await db.AuditEvents.IgnoreQueryFilters().AnyAsync(a => a.Action == "optimization.run" && a.ResourceId == failed.Id.ToString()
                                                                         && a.Outcome == AuditOutcome.Failed));
    }

    [Fact]
    public void Optimality_cannot_be_claimed_without_an_optimal_solver_status()
    {
        var run = new OptimizationRun(Guid.NewGuid(), "OPT-1", OptimizationKind.Transfers, null, 7, false, null, 10, "{}", Guid.NewGuid(), "x", DateTimeOffset.UtcNow);
        Assert.Throws<DomainException>(() => run.Complete(DateTimeOffset.UtcNow, "FEASIBLE", true, 0.01m, 1, 1, 1, 1, 0, null, 1, null, "{}", null));
    }
}
