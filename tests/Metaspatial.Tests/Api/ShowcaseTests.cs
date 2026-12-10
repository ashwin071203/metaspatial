using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Metaspatial.Contracts.Admin;
using Metaspatial.Contracts.Auth;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Testcontainers.PostgreSql;

namespace Metaspatial.Tests.Api;

/// <summary>A server in showcase mode: the demo company plus one-click sign-in, next to a real organization.</summary>
public sealed class ShowcaseFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly PostgreSqlContainer _db = new PostgreSqlBuilder("postgres:17-alpine").Build();

    public async Task InitializeAsync() { await _db.StartAsync(); _ = Server; }
    public new async Task DisposeAsync() { await base.DisposeAsync(); await _db.DisposeAsync(); }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Metaspatial", _db.GetConnectionString());
        builder.UseSetting("Database:MigrateOnStartup", "true");
        builder.UseSetting("Seed:Demo", "true");
        builder.UseSetting("Seed:DemoPassword", ApiFactory.DemoPassword);
        builder.UseSetting("Demo:OneClick", "true");
        builder.UseSetting("RateLimiting:LoginPerMinute", "1000");
        builder.UseSetting("Simulation:HostEnabled", "false");
    }

    public HttpClient Client()
    {
        var c = CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        c.DefaultRequestHeaders.Add("X-Metaspatial-Client", "tests");
        return c;
    }
}

public class ShowcaseTests(ShowcaseFactory app) : IClassFixture<ShowcaseFactory>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private async Task<(HttpClient Client, Guid Workspace)> DemoAs(string email)
    {
        var c = app.Client();
        var res = await c.PostAsJsonAsync("/api/v1/auth/demo", new DemoSignInRequest(email));
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"{(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        var me = (await res.Content.ReadFromJsonAsync<MeResponse>(Json))!;
        return (c, me.Memberships.Single().WorkspaceId);
    }

    [Fact]
    public async Task The_sign_in_page_offers_every_demo_role_for_one_click_access()
    {
        var status = (await app.Client().GetFromJsonAsync<SystemStatusDto>("/api/v1/system/status", Json))!;
        Assert.True(status.DemoEnabled);
        Assert.True(status.DemoOneClick);
        Assert.Equal(7, status.DemoAccounts.Count);
        Assert.Contains(status.DemoAccounts, a => a.RoleKey == "director" && a.DisplayName.Length > 0);
    }

    [Fact]
    public async Task A_visitor_signs_in_without_a_password_and_works_in_a_shared_demo()
    {
        var (director, ws) = await DemoAs("director@southern.example");
        var ctx = (await director.GetFromJsonAsync<WorkspaceContextDto>($"/api/v1/workspaces/{ws}/context", Json))!;
        Assert.True(ctx.SharedDemo);
        Assert.True(ctx.IsSimulated);
        Assert.Contains("approvals.decide", ctx.Permissions);
        Assert.Contains("directives.submit", ctx.Permissions);
        Assert.Equal(HttpStatusCode.OK, (await director.GetAsync($"/api/v1/workspaces/{ws}/network")).StatusCode);
    }

    [Fact]
    public async Task The_shared_demo_cannot_be_broken_for_the_next_visitor()
    {
        var (admin, ws) = await DemoAs("admin@southern.example");
        var ctx = (await admin.GetFromJsonAsync<WorkspaceContextDto>($"/api/v1/workspaces/{ws}/context", Json))!;
        Assert.DoesNotContain("members.manage", ctx.Permissions);
        Assert.DoesNotContain("roles.manage", ctx.Permissions);
        Assert.DoesNotContain("masterdata.manage", ctx.Permissions);
        Assert.Contains("audit.read", ctx.Permissions);

        var roles = (await admin.GetFromJsonAsync<List<RoleDto>>($"/api/v1/workspaces/{ws}/admin/roles", Json))!;
        var invite = await admin.PostAsJsonAsync($"/api/v1/workspaces/{ws}/admin/invitations",
            new InviteMemberRequest("someone@example.com", "Someone", roles.First().Id));
        Assert.Equal(HttpStatusCode.Forbidden, invite.StatusCode);

        var change = await admin.PostAsJsonAsync("/api/v1/auth/password/change", new ChangePasswordRequest(ApiFactory.DemoPassword, "Hijacked-Pass-2026!"));
        Assert.Equal(HttpStatusCode.Forbidden, change.StatusCode);
    }

    [Fact]
    public async Task One_click_access_never_opens_an_account_outside_the_demo_company()
    {
        var c = app.Client();
        // The second (isolation-test) organization and unknown emails are refused.
        Assert.Equal(HttpStatusCode.NotFound, (await c.PostAsJsonAsync("/api/v1/auth/demo", new DemoSignInRequest("admin@northwind.example"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await c.PostAsJsonAsync("/api/v1/auth/demo", new DemoSignInRequest("owner@realcompany.test"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/v1/auth/me")).StatusCode);
    }
}
