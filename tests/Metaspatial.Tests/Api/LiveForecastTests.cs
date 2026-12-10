using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Metaspatial.Contracts.Admin;
using Metaspatial.Contracts.Auth;
using Metaspatial.Contracts.Directives;
using Metaspatial.Contracts.MasterData;
using Metaspatial.Contracts.Operations;
using Metaspatial.Contracts.Proposals;
using Metaspatial.Contracts.Scenarios;

namespace Metaspatial.Tests.Api;

/// <summary>
/// Forecasts in a live workspace: a directive plans from recorded stock and demand, an approved option becomes real planned
/// shipments and open orders for people to depart and receive, and Scenario Studio runs what-ifs without touching records.
/// </summary>
public class LiveForecastTests(FreshInstallFactory app) : IClassFixture<FreshInstallFactory>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static async Task<T> Read<T>(HttpResponseMessage res, HttpStatusCode expected = HttpStatusCode.OK)
    {
        Assert.True(res.StatusCode == expected, $"{(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        return (await res.Content.ReadFromJsonAsync<T>(Json))!;
    }

    private static async Task Status(HttpResponseMessage res, HttpStatusCode expected, string? contains = null)
    {
        var body = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == expected, $"{(int)res.StatusCode}: {body}");
        if (contains is not null) Assert.Contains(contains, body);
    }

    private static async Task Import(HttpClient c, string path, string csv)
    {
        var r = await Read<ImportResultDto>(await c.PostAsync(path, new StringContent(csv, Encoding.UTF8, "text/csv")));
        Assert.True(r.Applied, string.Join("; ", r.Errors.Select(e => $"{e.Row}: {e.Message}")));
    }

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

    private static async Task<DirectiveDetailDto> RunDirective(HttpClient c, Guid ws, string text)
    {
        var d = await Read<DirectiveDetailDto>(await c.PostAsJsonAsync($"/api/v1/workspaces/{ws}/directives", new { text }), HttpStatusCode.Accepted);
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (d.Directive.Status is not ("Completed" or "Failed"))
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException();
            await Task.Delay(100);
            d = (await c.GetFromJsonAsync<DirectiveDetailDto>($"/api/v1/workspaces/{ws}/directives/{d.Directive.Id}", Json))!;
        }
        return d;
    }

    [Fact]
    public async Task Directives_plan_from_recorded_data_and_approved_plans_become_real_work()
    {
        var (admin, ws) = await app.AdminAsync();
        var m = $"/api/v1/workspaces/{ws}/master/imports";
        await Import(admin, $"{m}/categories", "name\nTelevisions\n");
        await Import(admin, $"{m}/sites",
            "code,name,city,kind,latitude,longitude,capacity_m3\nCHN-HUB,Chennai Hub,Chennai,Hub,13.08,80.27,5000\nMDU-DC,Madurai DC,Madurai,Regional,9.93,78.12,1500\n");
        await Import(admin, $"{m}/lanes", "origin_code,destination_code,distance_km,transit_hours,toll_per_trip\nCHN-HUB,MDU-DC,460,9,900\n");
        await Import(admin, $"{m}/vehicles",
            "registration,type,capacity_m3,payload_kg,cost_per_km,home_site_code\nTN 01 AB 1,Truck20Ft,30,7000,40,CHN-HUB\nTN 01 AB 2,Truck20Ft,30,7000,40,CHN-HUB\n");
        await Import(admin, $"{m}/products", "sku,name,category,unit_cost,unit_price,unit_volume_m3\nTV-55,55in TV,Televisions,30000,40000,0.2\n");
        await Import(admin, $"{m}/suppliers", "code,name,city,categories,lead_time_days\nKNK,Konkan Imports,Mumbai,Televisions,5\n");
        await Import(admin, $"{m}/stock-policies", "site_code,sku,safety_stock,reorder_point\nCHN-HUB,TV-55,50,100\nMDU-DC,TV-55,30,60\n");

        var director = await Member(admin, ws, "director");
        var logistics = await Member(admin, ws, "logistics");

        // Recorded data: the hub holds 600, Madurai 10 and sells 10 a day.
        var inv = $"/api/v1/workspaces/{ws}/inventory/imports";
        var monthAgo = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(5.5)).AddDays(-30);
        await Import(director, $"{inv}/opening-stock", $"site_code,sku,quantity,as_of\nCHN-HUB,TV-55,600,{monthAgo:yyyy-MM-dd}\nMDU-DC,TV-55,10,{monthAgo:yyyy-MM-dd}\n");
        await Import(director, $"{inv}/sales-history", $"site_code,sku,date,quantity\nMDU-DC,TV-55,{monthAgo.AddDays(25):yyyy-MM-dd},280\n");

        // A directive plans from it; the plan is a forecast and the approved option creates real, planned work.
        var d = await RunDirective(director, ws, "Prevent TV stock-outs in Madurai over the next 7 days within ₹5 lakh");
        Assert.Equal("Completed", d.Directive.Status);
        var option = d.Plan!.Options.Where(o => o.Moves.Count > 0).OrderByDescending(o => o.Recommended).First();
        var proposal = await Read<ProposalDetailDto>(await director.PostAsJsonAsync($"/api/v1/workspaces/{ws}/directives/{d.Directive.Id}/proposals",
            new CreateProposalRequest(option.Key, "Madurai runs out in a day.")), HttpStatusCode.Created);
        var done = await Read<ProposalDetailDto>(await logistics.PostAsJsonAsync($"/api/v1/workspaces/{ws}/proposals/{proposal.Proposal.Id}/approve",
            new DecisionRequest("Go.")));
        Assert.Equal("Executed", done.Proposal.Status);
        var shipped = Assert.Single(done.Execution!.Shipments.Select(s => s.ToCode).Distinct());
        Assert.Equal("MDU-DC", shipped);

        // Nothing moves until someone records it: the shipments wait as planned work the dispatcher can depart.
        var board = (await logistics.GetFromJsonAsync<LogisticsOverviewDto>($"/api/v1/workspaces/{ws}/logistics", Json))!;
        Assert.All(board.OpenShipments, s => Assert.True(s.Status == "Planned" && s.CanDepart));
        Assert.Equal(done.Execution.Shipments.Count, board.OpenShipments.Count);
        var departure = await Read<LogisticsShipmentDto>(await logistics.PostAsync($"/api/v1/workspaces/{ws}/logistics/shipments/{board.OpenShipments[0].Id}/depart", null));
        Assert.Equal("InTransit", departure.Status);

        // State-changing simulation tools are refused; what-ifs run on a copy of the recorded state.
        await Status(await director.PostAsJsonAsync($"/api/v1/workspaces/{ws}/checkpoints", new CaptureCheckpointRequest("Before")),
            HttpStatusCode.UnprocessableEntity, "live workspace");
        var lane = (await director.GetFromJsonAsync<List<LaneMasterDto>>($"/api/v1/workspaces/{ws}/master/lanes", Json))!.Single();
        var closure = new DisruptionSpecDto("LaneClosure", lane.Id, null, null, null, 0, 48);
        await Status(await director.PostAsJsonAsync($"/api/v1/workspaces/{ws}/disruptions", new InjectDisruptionsRequest([closure])),
            HttpStatusCode.UnprocessableEntity, "live workspace");
        await Status(await director.PostAsJsonAsync($"/api/v1/workspaces/{ws}/simulation/control", new { action = "step", stepMinutes = 60 }),
            HttpStatusCode.UnprocessableEntity);

        var scenario = await Read<ScenarioDetailDto>(await director.PostAsJsonAsync($"/api/v1/workspaces/{ws}/scenarios",
            new CreateScenarioRequest("Lane shut for two days", null, null, 7, [closure])), HttpStatusCode.Created);
        Assert.Equal("Completed", scenario.Scenario.Status);
        Assert.Equal("Recorded state (forecast)", scenario.Scenario.StartLabel);
        Assert.False(scenario.CanInject);
        await Status(await director.PostAsync($"/api/v1/workspaces/{ws}/scenarios/{scenario.Scenario.Id}/inject", null), HttpStatusCode.UnprocessableEntity);
    }
}
