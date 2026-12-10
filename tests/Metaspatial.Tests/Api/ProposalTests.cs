using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Metaspatial.Application.Directives;
using Metaspatial.Contracts.Auth;
using Metaspatial.Contracts.Directives;
using Metaspatial.Contracts.Network;
using Metaspatial.Contracts.Proposals;
using Metaspatial.Contracts.Simulation;
using Metaspatial.Domain.Proposals;
using Metaspatial.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Metaspatial.Tests.Api;

[Collection(ApiCollection.Name)]
public class ProposalTests(ApiFactory api)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private async Task<(HttpClient C, Guid Ws)> As(string email)
    {
        var c = await api.LoginAsync(email);
        var ws = (await c.GetFromJsonAsync<MeResponse>("/api/v1/auth/me", Json))!.Memberships.Single().WorkspaceId;
        return (c, ws);
    }

    private static async Task<T> Ok<T>(HttpResponseMessage res, HttpStatusCode expected = HttpStatusCode.OK)
    {
        Assert.True(res.StatusCode == expected, $"{(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        return (await res.Content.ReadFromJsonAsync<T>(Json))!;
    }

    private static async Task<DirectiveDetailDto> RunDirective(HttpClient c, Guid ws, string text)
    {
        var d = await Ok<DirectiveDetailDto>(await c.PostAsJsonAsync($"/api/v1/workspaces/{ws}/directives", new { text }), HttpStatusCode.Accepted);
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (true)
        {
            d = (await c.GetFromJsonAsync<DirectiveDetailDto>($"/api/v1/workspaces/{ws}/directives/{d.Directive.Id}", Json))!;
            if (d.Directive.Status is "Completed" or "Failed") return d;
            if (DateTime.UtcNow > deadline) throw new TimeoutException();
            await Task.Delay(100);
        }
    }

    private static Task<HttpResponseMessage> Propose(HttpClient c, Guid ws, Guid directiveId, string optionKey, string? note = null) =>
        c.PostAsJsonAsync($"/api/v1/workspaces/{ws}/directives/{directiveId}/proposals", new { optionKey, note });

    private static Task<HttpResponseMessage> Decide(HttpClient c, Guid ws, Guid id, string action, string? comment = null) =>
        c.PostAsJsonAsync($"/api/v1/workspaces/{ws}/proposals/{id}/{action}", new { comment });

    private async Task ResetNetwork(Guid ws)
    {
        var (planner, _) = await As("planner@southern.example");
        var res = await planner.PostAsJsonAsync($"/api/v1/workspaces/{ws}/simulation/control", new { action = "reset" });
        res.EnsureSuccessStatusCode();
    }

    /// <summary>Stores a proposal with a hand-built option (for cases a real plan cannot produce deterministically).</summary>
    private async Task<Guid> SeedProposal(Guid ws, Guid directiveId, decimal totalCost, Func<AppDbContext, Task<PlanOptionDto>> build)
    {
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var option = await build(db);
        var plannedAt = await db.Workspaces.IgnoreQueryFilters().Where(w => w.Id == ws).Select(w => w.SimulationTime).SingleAsync();
        var planner = await db.Users.SingleAsync(u => u.Email == "planner@southern.example");
        var count = await db.Proposals.IgnoreQueryFilters().CountAsync(p => p.WorkspaceId == ws);
        var p = new Proposal(ws, $"PRP-{count + 1:0000}", directiveId, "DIR-TEST", option.Key, option.Title, option.Description, "Test plan",
            JsonSerializer.Serialize(option, DirectiveService.Json), JsonSerializer.Serialize(new[] { option }, DirectiveService.Json), totalCost, 0, null,
            planner.Id, "Test planner", plannedAt);
        db.Proposals.Add(p);
        await db.SaveChangesAsync();
        return p.Id;
    }

    private static async Task<(Guid Id, string Sku)> ProductAt(AppDbContext db, Guid ws, string code)
    {
        var wh = await db.Warehouses.IgnoreQueryFilters().SingleAsync(w => w.WorkspaceId == ws && w.Code == code);
        var b = await db.InventoryBalances.IgnoreQueryFilters().Where(x => x.WorkspaceId == ws && x.WarehouseId == wh.Id).OrderBy(x => x.ProductId).FirstAsync();
        var sku = await db.Products.IgnoreQueryFilters().Where(x => x.Id == b.ProductId).Select(x => x.Sku).SingleAsync();
        return (b.ProductId, sku);
    }

    [Fact]
    public async Task Planner_proposes_a_logistics_manager_approves_and_the_plan_runs_in_the_simulation()
    {
        var (director, ws) = await As("director@southern.example");
        var (planner, _) = await As("planner@southern.example");
        var (logistics, _) = await As("logistics@southern.example");
        try
        {
            var d = await RunDirective(director, ws, "Prevent TV and smartphone stock-outs in Coimbatore over the next 7 days within ₹5 lakh");
            var option = d.Plan!.Options.Single(o => o.Key == "expedite");

            // Keeping the schedule changes nothing, so it cannot be proposed.
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Propose(planner, ws, d.Directive.Id, "baseline")).StatusCode);

            var created = await Ok<ProposalDetailDto>(await Propose(planner, ws, d.Directive.Id, "expedite", "Coimbatore runs out tomorrow."), HttpStatusCode.Created);
            Assert.Equal("Pending", created.Proposal.Status);
            Assert.Equal(option.TotalCost, created.Proposal.TotalCost);
            Assert.Contains(created.Routing, r => r.RoleName == "Logistics Manager");
            Assert.False(created.Viewer.CanDecide); // the planner proposed it and has no approvals.decide
            Assert.True(created.Viewer.CanWithdraw);
            Assert.Equal(HttpStatusCode.Conflict, (await Propose(planner, ws, d.Directive.Id, "expedite")).StatusCode);

            // Pending proposals are drawn on the twin as ghosts until decided.
            var previews = (await planner.GetFromJsonAsync<List<ProposalPreviewDto>>($"/api/v1/workspaces/{ws}/proposals/previews", Json))!;
            var ghost = Assert.Single(previews, p => p.Id == created.Proposal.Id);
            Assert.Equal(option.Moves.Sum(m => m.Trucks), ghost.Moves.Sum(m => m.Trucks));

            // A second proposal from the same directive is superseded once the first executes.
            var rival = await SeedProposal(ws, d.Directive.Id, 1000, _ => Task.FromResult(option with { Key = "rival", Title = "Rival" }));

            var seen = await Ok<ProposalDetailDto>(await logistics.GetAsync($"/api/v1/workspaces/{ws}/proposals/{created.Proposal.Id}"));
            Assert.True(seen.Viewer.CanDecide);

            var done = await Ok<ProposalDetailDto>(await Decide(logistics, ws, created.Proposal.Id, "approve", "Go."));
            Assert.Equal("Executed", done.Proposal.Status);
            Assert.Equal("Logistics Manager", done.Decisions.Single().RoleName);
            Assert.NotNull(done.Execution);
            Assert.Equal(option.Moves.Sum(m => m.Trucks), done.Execution!.Shipments.Count);
            Assert.Equal(option.Moves.Sum(m => m.Units), done.Execution.Shipments.Sum(s => s.Units));
            Assert.All(done.Execution.Shipments, s => Assert.Equal("CBE-DC", s.ToCode));

            var rivalNow = await Ok<ProposalDetailDto>(await logistics.GetAsync($"/api/v1/workspaces/{ws}/proposals/{rival}"));
            Assert.Equal("Superseded", rivalNow.Proposal.Status);
            var after = (await planner.GetFromJsonAsync<List<ProposalPreviewDto>>($"/api/v1/workspaces/{ws}/proposals/previews", Json))!;
            Assert.DoesNotContain(after, p => p.Id == created.Proposal.Id || p.Id == rival);

            // The shipments are real: they show on the network, then depart and arrive as the clock runs.
            var net = (await planner.GetFromJsonAsync<NetworkSnapshotDto>($"/api/v1/workspaces/{ws}/network", Json))!;
            var numbers = done.Execution.Shipments.Select(s => s.Number).ToHashSet();
            Assert.Equal(numbers.Count, net.Shipments.Count(s => numbers.Contains(s.Number) && s.Status == "Planned"));
            for (var i = 0; i < 2; i++)
                await planner.PostAsJsonAsync($"/api/v1/workspaces/{ws}/simulation/control", new { action = "step", stepMinutes = 720 });
            var events = (await planner.GetFromJsonAsync<List<SimulationEventDto>>($"/api/v1/workspaces/{ws}/simulation/events?limit=200", Json))!;
            Assert.Contains(events, e => e.Kind == "ProposalExecuted" && e.Title.StartsWith(done.Proposal.Number));
            Assert.All(numbers, n => Assert.Contains(events, e => e.Kind == "ShipmentDelivered" && e.Title.StartsWith(n)));

            // Approving again is impossible: it is closed.
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Decide(logistics, ws, created.Proposal.Id, "approve")).StatusCode);
        }
        finally { await ResetNetwork(ws); }
    }

    [Fact]
    public async Task Proposers_cannot_approve_their_own_and_approvers_are_held_to_their_limit()
    {
        var (director, ws) = await As("director@southern.example");
        var (planner, _) = await As("planner@southern.example");
        var (logistics, _) = await As("logistics@southern.example");
        var (finance, _) = await As("finance@southern.example");
        var d = await RunDirective(director, ws, "Prevent TV and smartphone stock-outs in Coimbatore over the next 7 days within ₹5 lakh");

        // Segregation of duties: the director proposed it, so the director cannot approve it despite the highest limit.
        var own = await Ok<ProposalDetailDto>(await Propose(director, ws, d.Directive.Id, "expedite"), HttpStatusCode.Created);
        Assert.False(own.Viewer.CanDecide);
        Assert.Contains("segregation of duties", own.Viewer.CannotDecideReason);
        var selfApprove = await Decide(director, ws, own.Proposal.Id, "approve");
        Assert.Equal(HttpStatusCode.Forbidden, selfApprove.StatusCode);
        Assert.Contains("segregation of duties", await selfApprove.Content.ReadAsStringAsync());

        // Planners have no approvals.decide at all.
        Assert.Equal(HttpStatusCode.Forbidden, (await Decide(planner, ws, own.Proposal.Id, "approve")).StatusCode);

        // ₹10 L exceeds the logistics manager's ₹5 L limit; finance (₹50 L) may decide it.
        var big = await SeedProposal(ws, d.Directive.Id, 1_000_000, _ => Task.FromResult(d.Plan!.Options.Single(o => o.Key == "expedite") with { Key = "big" }));
        var tooHigh = await Decide(logistics, ws, big, "approve");
        Assert.Equal(HttpStatusCode.Forbidden, tooHigh.StatusCode);
        Assert.Contains("approval limit", await tooHigh.Content.ReadAsStringAsync());
        var view = await Ok<ProposalDetailDto>(await finance.GetAsync($"/api/v1/workspaces/{ws}/proposals/{big}"));
        Assert.True(view.Viewer.CanDecide);
        Assert.DoesNotContain(view.Routing, r => r.RoleName == "Logistics Manager");

        // Rejection needs a reason, and closes the proposal.
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Decide(finance, ws, big, "reject", "  ")).StatusCode);
        var rejected = await Ok<ProposalDetailDto>(await Decide(finance, ws, big, "reject", "Too expensive for the benefit."));
        Assert.Equal("Rejected", rejected.Proposal.Status);
        Assert.Equal("Too expensive for the benefit.", rejected.Proposal.Outcome);

        // Only the proposer can withdraw.
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await planner.PostAsync($"/api/v1/workspaces/{ws}/proposals/{own.Proposal.Id}/withdraw", null)).StatusCode);
        var withdrawn = await Ok<ProposalDetailDto>(await director.PostAsync($"/api/v1/workspaces/{ws}/proposals/{own.Proposal.Id}/withdraw", null));
        Assert.Equal("Withdrawn", withdrawn.Proposal.Status);

        // Denials are audited.
        var (admin, _) = await As("admin@southern.example");
        var audit = await admin.GetStringAsync($"/api/v1/workspaces/{ws}/audit?pageSize=100");
        Assert.Contains("proposal.approve", audit);
        Assert.Contains("Denied", audit);
    }

    [Fact]
    public async Task A_plan_the_network_can_no_longer_support_fails_cleanly_without_changing_anything()
    {
        var (director, ws) = await As("director@southern.example");
        var (logistics, _) = await As("logistics@southern.example");
        var d = await RunDirective(director, ws, "Assess stock-out risk in Coimbatore for 3 days");
        var (product, sku) = (Guid.Empty, "");
        var id = await SeedProposal(ws, d.Directive.Id, 20_000, async db =>
        {
            (product, sku) = await ProductAt(db, ws, "CHN-HUB");
            var hub = await db.Warehouses.IgnoreQueryFilters().SingleAsync(w => w.WorkspaceId == ws && w.Code == "CHN-HUB");
            var cbe = await db.Warehouses.IgnoreQueryFilters().SingleAsync(w => w.WorkspaceId == ws && w.Code == "CBE-DC");
            var lane = await db.TransportLanes.IgnoreQueryFilters().SingleAsync(l => l.WorkspaceId == ws && l.OriginWarehouseId == hub.Id && l.DestinationWarehouseId == cbe.Id);
            var now = await db.Workspaces.IgnoreQueryFilters().Where(w => w.Id == ws).Select(w => w.SimulationTime).SingleAsync();
            return new PlanOptionDto("stale", "Impossible transfer", "More than the hub holds.",
                [new PlannedMoveDto(hub.Id, "CHN-HUB", cbe.Id, "CBE-DC", lane.Id, 1, 9_999_999, 0, 1, now.AddHours(1), now.AddHours(10), 20_000,
                    [new MoveLineDto(product, sku, 9_999_999)])],
                [], 20_000, 0, 20_000, 9_999_999, 0, 0, 0, 0, true, true, []);
        });

        var before = (await logistics.GetFromJsonAsync<NetworkSnapshotDto>($"/api/v1/workspaces/{ws}/network", Json))!.Shipments.Count;
        var result = await Ok<ProposalDetailDto>(await Decide(logistics, ws, id, "approve"));
        Assert.Equal("Failed", result.Proposal.Status);
        Assert.Contains(sku, result.Proposal.Outcome);
        Assert.Null(result.Execution);
        Assert.Equal("Approved", result.Decisions.Single().Decision);
        var after = (await logistics.GetFromJsonAsync<NetworkSnapshotDto>($"/api/v1/workspaces/{ws}/network", Json))!.Shipments.Count;
        Assert.Equal(before, after);
    }

    [Fact]
    public async Task Approved_spot_purchases_arrive_through_the_engine_and_reset_removes_them()
    {
        var (director, ws) = await As("director@southern.example");
        var (finance, _) = await As("finance@southern.example");
        var (planner, _) = await As("planner@southern.example");
        var d = await RunDirective(director, ws, "Assess stock-out risk in Coimbatore for 3 days");
        try
        {
            Guid product = Guid.Empty;
            var id = await SeedProposal(ws, d.Directive.Id, 150_000, async db =>
            {
                (product, var sku) = await ProductAt(db, ws, "CBE-DC");
                var cbe = await db.Warehouses.IgnoreQueryFilters().SingleAsync(w => w.WorkspaceId == ws && w.Code == "CBE-DC");
                var now = await db.Workspaces.IgnoreQueryFilters().Where(w => w.Id == ws).Select(w => w.SimulationTime).SingleAsync();
                return new PlanOptionDto("spot", "Spot buy", "Direct supplier delivery.", [],
                    [new PlannedPurchaseDto(cbe.Id, "CBE-DC", product, sku, 100, 150_000, now.AddHours(72))],
                    0, 150_000, 150_000, 0, 0, 0, 0, 0, true, true, []);
            });

            var done = await Ok<ProposalDetailDto>(await Decide(finance, ws, id, "approve"));
            Assert.Equal("Executed", done.Proposal.Status);
            var po = Assert.Single(done.Execution!.Orders);
            Assert.Equal(100, po.Units);

            for (var i = 0; i < 4; i++)
                await planner.PostAsJsonAsync($"/api/v1/workspaces/{ws}/simulation/control", new { action = "step", stepMinutes = 1440 });
            var events = (await planner.GetFromJsonAsync<List<SimulationEventDto>>($"/api/v1/workspaces/{ws}/simulation/events?limit=200", Json))!;
            var receipt = Assert.Single(events, e => e.Kind == "SupplierReceipt" && e.Title.StartsWith(po.Number));
            Assert.Equal(po.ExpectedArrival, receipt.OccurredAt);
        }
        finally { await ResetNetwork(ws); }

        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(0, await db.SupplierOrders.IgnoreQueryFilters().CountAsync(o => o.WorkspaceId == ws && o.ProposalId != null)); // seeded supplier history stays
    }

    [Fact]
    public async Task Proposals_are_invisible_across_tenants()
    {
        var (director, ws) = await As("director@southern.example");
        var (planner, _) = await As("planner@southern.example");
        var d = await RunDirective(director, ws, "Prevent TV and smartphone stock-outs in Coimbatore over the next 7 days within ₹5 lakh");
        var p = await Ok<ProposalDetailDto>(await Propose(planner, ws, d.Directive.Id, "expedite"), HttpStatusCode.Created);

        var (outsider, otherWs) = await As("director@northwind.example");
        Assert.Equal(HttpStatusCode.NotFound, (await outsider.GetAsync($"/api/v1/workspaces/{otherWs}/proposals/{p.Proposal.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Decide(outsider, otherWs, p.Proposal.Id, "approve")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Propose(outsider, otherWs, d.Directive.Id, "expedite")).StatusCode);

        await planner.PostAsync($"/api/v1/workspaces/{ws}/proposals/{p.Proposal.Id}/withdraw", null);
    }
}
