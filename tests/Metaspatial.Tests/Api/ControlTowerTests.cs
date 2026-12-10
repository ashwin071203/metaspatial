using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Metaspatial.Contracts.Admin;
using Metaspatial.Contracts.Auth;
using Metaspatial.Contracts.Directives;
using Metaspatial.Contracts.MasterData;

namespace Metaspatial.Tests.Api;

/// <summary>
/// The control tower (directive workforce) with an optimiser available: the task graph gains an "optimise" step whose solver plan
/// is costed alongside the heuristic options, and an optimiser outage never fails the directive.
/// </summary>
public class ControlTowerTests(IntelligenceFactory app) : IClassFixture<IntelligenceFactory>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static (Guid Ws, HttpClient Director)? _seed;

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

    /// <summary>The Madurai DC holds 10 TVs and sells 20 a day; the Chennai hub holds 1,000 and two trucks.</summary>
    private async Task<(HttpClient Director, Guid Ws)> SeedAsync()
    {
        var (admin, ws) = await app.AdminAsync();
        await Gate.WaitAsync();
        try
        {
            if (_seed is { } s) return (s.Director, s.Ws);
            var director = await Member(admin, ws, "director");
            var m = $"/api/v1/workspaces/{ws}/master/imports";
            await Read<ImportResultDto>(await Import(admin, $"{m}/categories", "name\nTelevisions\n"));
            await Read<ImportResultDto>(await Import(admin, $"{m}/sites",
                "code,name,city,kind,latitude,longitude,capacity_m3\nCHN-HUB,Chennai Hub,Chennai,Hub,13.08,80.27,5000\nMDU-DC,Madurai DC,Madurai,Regional,9.93,78.12,1500\n"));
            await Read<ImportResultDto>(await Import(admin, $"{m}/products",
                "sku,name,category,unit_cost,unit_price,unit_volume_m3\nTV-55,55in TV,Televisions,100,150,0.2\n"));
            await Read<ImportResultDto>(await Import(admin, $"{m}/lanes", "origin_code,destination_code,distance_km,transit_hours\nCHN-HUB,MDU-DC,120,3\n"));
            await Read<ImportResultDto>(await Import(admin, $"{m}/vehicles",
                "registration,capacity_m3,payload_kg,cost_per_km,home_site_code\nTN01AA1111,32,7000,20,CHN-HUB\nTN01AA2222,32,7000,20,CHN-HUB\n"));
            var inv = $"/api/v1/workspaces/{ws}/inventory/imports";
            var ist = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(5.5)).Date;
            var history = new StringBuilder("site_code,sku,date,quantity\n");
            for (var d = 60; d >= 1; d--) history.Append($"CHN-HUB,TV-55,{ist.AddDays(-d):yyyy-MM-dd},1\nMDU-DC,TV-55,{ist.AddDays(-d):yyyy-MM-dd},20\n");
            Assert.True((await Read<ImportResultDto>(await Import(director, $"{inv}/sales-history", history.ToString()))).Applied);
            Assert.True((await Read<ImportResultDto>(await Import(director, $"{inv}/opening-stock", "site_code,sku,quantity\nCHN-HUB,TV-55,1000\nMDU-DC,TV-55,10\n"))).Applied);
            _seed = (ws, director);
            return (director, ws);
        }
        finally { Gate.Release(); }
    }

    private async Task<DirectiveDetailDto> Run(HttpClient c, Guid ws, string text)
    {
        var submitted = await Read<DirectiveDetailDto>(await c.PostAsJsonAsync($"/api/v1/workspaces/{ws}/directives", new { text }), HttpStatusCode.Accepted);
        Assert.Contains("optimise", submitted.Tasks.Select(t => t.Key));
        var deadline = DateTime.UtcNow.AddSeconds(app.RealMl ? 120 : 30);
        while (true)
        {
            var d = (await c.GetFromJsonAsync<DirectiveDetailDto>($"/api/v1/workspaces/{ws}/directives/{submitted.Directive.Id}", Json))!;
            if (d.Directive.Status is "Completed" or "Failed") return d;
            Assert.True(DateTime.UtcNow < deadline, $"Directive still {d.Directive.Status}.");
            await Task.Delay(100);
        }
    }

    [Fact]
    public async Task Optimiser_step_adds_a_solver_plan_that_is_costed_with_the_other_options()
    {
        var (director, ws) = await SeedAsync();
        var d = await Run(director, ws, "Prevent TV stock-outs in Madurai over the next 7 days");

        Assert.Equal("Completed", d.Directive.Status);
        var keys = d.Tasks.Select(t => t.Key).ToList();
        Assert.True(keys.IndexOf("optimise") < keys.IndexOf("finance"), "finance must run after the optimiser");
        var optimise = d.Tasks.Single(t => t.Key == "optimise");
        Assert.Equal("Succeeded", optimise.Status);
        Assert.StartsWith("Solver plan (", optimise.Summary);

        var option = Assert.Single(d.Plan!.Options, o => o.Key == "optimised");
        Assert.Contains("OR-Tools", option.Title);
        var move = Assert.Single(option.Moves);
        Assert.Equal(("CHN-HUB", "MDU-DC"), (move.FromCode, move.ToCode));
        Assert.True(move.Units > 0);
        Assert.True(option.TotalCost > 0); // costed by the finance agent like every other option
        if (!app.RealMl)
        {
            Assert.Contains(option.Caveats, c => c.StartsWith("Proven optimal")); // the scripted solver reports OPTIMAL
            var sent = app.Scripted.Optimisations.Last(o => o.Kind == "transfers").Request;
            Assert.Equal(2, sent.GetProperty("lanes").GetArrayLength());
            Assert.Equal(2, sent.GetProperty("vehicles").GetArrayLength());
        }
    }

    [Fact]
    public async Task Optimiser_outage_does_not_fail_the_directive()
    {
        if (app.RealMl) return; // the outage is simulated with the scripted service
        var (director, ws) = await SeedAsync();
        app.Scripted.FailNext = true;
        var d = await Run(director, ws, "Prevent TV stock-outs in Madurai over the next 7 days");

        Assert.Equal("Completed", d.Directive.Status);
        var optimise = d.Tasks.Single(t => t.Key == "optimise");
        Assert.Equal("Succeeded", optimise.Status);
        Assert.StartsWith("Optimiser not used:", optimise.Summary);
        Assert.DoesNotContain(d.Plan!.Options, o => o.Key == "optimised");
        Assert.Contains(d.Plan.Options, o => o.Key == "baseline");
    }
}
