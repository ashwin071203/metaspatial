using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Metaspatial.Contracts.Admin;
using Metaspatial.Contracts.Auth;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Testcontainers.PostgreSql;

namespace Metaspatial.Tests.Api;

/// <summary>A production-like installation: empty database, no demo companies, a known setup code.</summary>
public sealed class FreshInstallFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    public const string SetupCode = "TEST-SETUP-CODE";
    public const string AdminEmail = "owner@acme.test";
    public const string AdminPassword = "Owner-Pass-2026!";
    private readonly PostgreSqlContainer _db = new PostgreSqlBuilder("postgres:17-alpine").Build();
    private readonly SemaphoreSlim _setup = new(1, 1);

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
    }

    public HttpClient Client()
    {
        var c = CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        c.DefaultRequestHeaders.Add("X-Metaspatial-Client", "tests");
        return c;
    }

    /// <summary>Runs first-run setup once for the fixture and returns a signed-in administrator.</summary>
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

public class FreshInstallTests(FreshInstallFactory app) : IClassFixture<FreshInstallFactory>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static async Task<T> Read<T>(HttpResponseMessage res, HttpStatusCode expected = HttpStatusCode.OK)
    {
        Assert.True(res.StatusCode == expected, $"{(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        return (await res.Content.ReadFromJsonAsync<T>(Json))!;
    }

    private async Task<(InvitationLinkDto Link, RoleDto Role)> Invite(HttpClient admin, Guid ws, string email, string roleKey)
    {
        var roles = (await admin.GetFromJsonAsync<List<RoleDto>>($"/api/v1/workspaces/{ws}/admin/roles", Json))!;
        var role = roles.Single(r => r.Key == roleKey);
        var link = await Read<InvitationLinkDto>(await admin.PostAsJsonAsync($"/api/v1/workspaces/{ws}/admin/invitations",
            new InviteMemberRequest(email, "Invited Person", role.Id)));
        return (link, role);
    }

    private static string TokenOf(InvitationLinkDto link) => link.LinkPath["/invite/".Length..];

    [Fact]
    public async Task An_empty_installation_has_no_demo_data_and_requires_setup_with_the_code()
    {
        var c = app.Client();
        var status = (await c.GetFromJsonAsync<SystemStatusDto>("/api/v1/system/status", Json))!;
        Assert.False(status.DemoEnabled);
        Assert.Empty(status.DemoAccounts);

        if (status.SetupRequired)
        {
            var wrong = await c.PostAsJsonAsync("/api/v1/system/setup", new SetupRequest("WRONG", "X", "Y", "Z", "z@x.test", "Some-Pass-2026!"));
            Assert.Equal(HttpStatusCode.Forbidden, wrong.StatusCode);
            var demoLogin = await c.PostAsJsonAsync("/api/v1/auth/login", new { email = "director@southern.example", password = "Test-Demo-Pass-2026!" });
            Assert.Equal(HttpStatusCode.Unauthorized, demoLogin.StatusCode);
        }

        var (admin, ws) = await app.AdminAsync();
        var ctx = (await admin.GetFromJsonAsync<WorkspaceContextDto>($"/api/v1/workspaces/{ws}/context", Json))!;
        Assert.False(ctx.IsSimulated);
        Assert.Equal("admin", ctx.RoleKey);
        Assert.Equal("Acme Distribution", ctx.OrganizationName);
        Assert.True(Math.Abs((ctx.SimulationTime - DateTimeOffset.UtcNow).TotalMinutes) < 5, "a live workspace reports real time");

        var again = await app.Client().PostAsJsonAsync("/api/v1/system/setup",
            new SetupRequest(FreshInstallFactory.SetupCode, "Other", "Other", "Mallory", "m@x.test", "Some-Pass-2026!"));
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.False((await c.GetFromJsonAsync<SystemStatusDto>("/api/v1/system/status", Json))!.SetupRequired);

        // A fresh workspace is empty: no sites, no stock.
        var network = await admin.GetStringAsync($"/api/v1/workspaces/{ws}/network");
        Assert.Contains("\"warehouses\":[]", network);
    }

    [Fact]
    public async Task An_invited_person_joins_with_the_role_and_a_live_workspace_has_no_simulation_clock()
    {
        var (admin, ws) = await app.AdminAsync();
        var email = $"director-{Guid.NewGuid():N}@acme.test";
        var (link, role) = await Invite(admin, ws, email, "director");
        Assert.Equal("Pending", link.Invitation.Status);

        // A second invitation to the same person is refused while the first is pending.
        var dup = await admin.PostAsJsonAsync($"/api/v1/workspaces/{ws}/admin/invitations", new InviteMemberRequest(email, "X", role.Id));
        Assert.Equal(HttpStatusCode.Conflict, dup.StatusCode);

        var guest = app.Client();
        var preview = await Read<InvitationPreviewDto>(await guest.GetAsync($"/api/v1/auth/invitations/{TokenOf(link)}"));
        Assert.Equal(email, preview.Email);
        Assert.False(preview.AccountExists);
        Assert.Equal("Main network", preview.WorkspaceName);

        var weak = await guest.PostAsJsonAsync("/api/v1/auth/invitations/accept", new AcceptInvitationRequest(TokenOf(link), "short"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, weak.StatusCode);

        var me = await Read<MeResponse>(await guest.PostAsJsonAsync("/api/v1/auth/invitations/accept",
            new AcceptInvitationRequest(TokenOf(link), "Director-Pass-2026!")));
        Assert.Equal("director", me.Memberships.Single().RoleKey);

        // The link is single-use.
        Assert.Equal(HttpStatusCode.NotFound, (await app.Client().GetAsync($"/api/v1/auth/invitations/{TokenOf(link)}")).StatusCode);

        // Live workspaces have no simulation clock to run.
        var start = await guest.PostAsJsonAsync($"/api/v1/workspaces/{ws}/simulation/control", new { action = "start" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, start.StatusCode);

        // Inviting an existing member is refused.
        var again = await admin.PostAsJsonAsync($"/api/v1/workspaces/{ws}/admin/invitations", new InviteMemberRequest(email, "X", role.Id));
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
    }

    [Fact]
    public async Task Revoked_and_renewed_links_stop_working_and_only_administrators_can_invite()
    {
        var (admin, ws) = await app.AdminAsync();
        var (link, role) = await Invite(admin, ws, $"viewer-{Guid.NewGuid():N}@acme.test", "viewer");

        var renewed = await Read<InvitationLinkDto>(await admin.PostAsync($"/api/v1/workspaces/{ws}/admin/invitations/{link.Invitation.Id}/renew", null));
        Assert.Equal(HttpStatusCode.NotFound, (await app.Client().GetAsync($"/api/v1/auth/invitations/{TokenOf(link)}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await app.Client().GetAsync($"/api/v1/auth/invitations/{TokenOf(renewed)}")).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/v1/workspaces/{ws}/admin/invitations/{link.Invitation.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await app.Client().GetAsync($"/api/v1/auth/invitations/{TokenOf(renewed)}")).StatusCode);

        // A viewer who joins cannot invite anyone.
        var (viewerLink, _) = await Invite(admin, ws, $"viewer-{Guid.NewGuid():N}@acme.test", "viewer");
        var viewer = app.Client();
        await Read<MeResponse>(await viewer.PostAsJsonAsync("/api/v1/auth/invitations/accept", new AcceptInvitationRequest(TokenOf(viewerLink), "Viewer-Pass-2026!")));
        var denied = await viewer.PostAsJsonAsync($"/api/v1/workspaces/{ws}/admin/invitations", new InviteMemberRequest("x@acme.test", "X", role.Id));
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
    }

    [Fact]
    public async Task Administrators_can_issue_password_reset_links_and_remove_members_but_not_themselves()
    {
        var (admin, ws) = await app.AdminAsync();
        var email = $"planner-{Guid.NewGuid():N}@acme.test";
        var (link, _) = await Invite(admin, ws, email, "planner");
        var planner = app.Client();
        await Read<MeResponse>(await planner.PostAsJsonAsync("/api/v1/auth/invitations/accept", new AcceptInvitationRequest(TokenOf(link), "Planner-Pass-2026!")));

        var members = (await admin.GetFromJsonAsync<List<MemberDto>>($"/api/v1/workspaces/{ws}/admin/members", Json))!;
        var member = members.Single(m => m.Email == email);
        var self = members.Single(m => m.Email == FreshInstallFactory.AdminEmail);

        // Reset link → new password works, old one does not.
        var reset = await Read<PasswordResetLinkDto>(await admin.PostAsync($"/api/v1/workspaces/{ws}/admin/members/{member.MemberId}/password-reset-link", null));
        var q = System.Web.HttpUtility.ParseQueryString(new Uri("http://x" + reset.LinkPath).Query);
        var done = await app.Client().PostAsJsonAsync("/api/v1/auth/password/reset", new ResetPasswordRequest(Guid.Parse(q["user"]!), q["token"]!, "Planner-New-2026!"));
        Assert.Equal(HttpStatusCode.NoContent, done.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.Client().PostAsJsonAsync("/api/v1/auth/login", new { email, password = "Planner-Pass-2026!" })).StatusCode);
        var fresh = app.Client();
        Assert.Equal(HttpStatusCode.OK, (await fresh.PostAsJsonAsync("/api/v1/auth/login", new { email, password = "Planner-New-2026!" })).StatusCode);

        // The member changes it themselves.
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await fresh.PostAsJsonAsync("/api/v1/auth/password/change",
            new ChangePasswordRequest("wrong-current-1A!", "Planner-Third-2026!"))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await fresh.PostAsJsonAsync("/api/v1/auth/password/change",
            new ChangePasswordRequest("Planner-New-2026!", "Planner-Third-2026!"))).StatusCode);

        Assert.Equal(HttpStatusCode.Forbidden, (await admin.DeleteAsync($"/api/v1/workspaces/{ws}/admin/members/{self.MemberId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/v1/workspaces/{ws}/admin/members/{member.MemberId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await fresh.GetAsync($"/api/v1/workspaces/{ws}/context")).StatusCode);

        var audit = await admin.GetStringAsync($"/api/v1/workspaces/{ws}/audit?action=member.remove");
        Assert.Contains(email, audit);
    }

    [Fact]
    public async Task An_administrator_issued_reset_pauses_spending_authority_so_a_reset_link_cannot_take_over_an_approver()
    {
        var (admin, ws) = await app.AdminAsync();
        var email = $"logistics-{Guid.NewGuid():N}@acme.test";
        var (link, _) = await Invite(admin, ws, email, "logistics");
        var owner = app.Client();
        await Read<MeResponse>(await owner.PostAsJsonAsync("/api/v1/auth/invitations/accept", new AcceptInvitationRequest(TokenOf(link), "Logistics-Pass-2026!")));
        var before = (await owner.GetFromJsonAsync<WorkspaceContextDto>($"/api/v1/workspaces/{ws}/context", Json))!;
        Assert.Equal(500_000, before.ApprovalLimit);
        Assert.Contains("approvals.decide", before.Permissions);
        Assert.Null(before.ApprovalsPausedUntil);

        // Whoever uses the reset link signs in with the new password, but without approval authority for 24 hours.
        var member = (await admin.GetFromJsonAsync<List<MemberDto>>($"/api/v1/workspaces/{ws}/admin/members", Json))!.Single(m => m.Email == email);
        var reset = await Read<PasswordResetLinkDto>(await admin.PostAsync($"/api/v1/workspaces/{ws}/admin/members/{member.MemberId}/password-reset-link", null));
        var q = System.Web.HttpUtility.ParseQueryString(new Uri("http://x" + reset.LinkPath).Query);
        Assert.Equal(HttpStatusCode.NoContent, (await app.Client().PostAsJsonAsync("/api/v1/auth/password/reset",
            new ResetPasswordRequest(Guid.Parse(q["user"]!), q["token"]!, "Taken-Over-2026!"))).StatusCode);
        var holder = app.Client();
        Assert.Equal(HttpStatusCode.OK, (await holder.PostAsJsonAsync("/api/v1/auth/login", new { email, password = "Taken-Over-2026!" })).StatusCode);

        var after = (await holder.GetFromJsonAsync<WorkspaceContextDto>($"/api/v1/workspaces/{ws}/context", Json))!;
        Assert.Equal(0, after.ApprovalLimit);
        Assert.DoesNotContain("approvals.decide", after.Permissions);
        Assert.NotNull(after.ApprovalsPausedUntil);
        Assert.InRange((after.ApprovalsPausedUntil!.Value - DateTimeOffset.UtcNow).TotalHours, 23.9, 24.1);
        // Endpoints guarded by the approvals permission refuse.
        Assert.Equal(HttpStatusCode.Forbidden, (await holder.PostAsJsonAsync($"/api/v1/workspaces/{ws}/proposals/{Guid.NewGuid()}/approve", new { })).StatusCode);
        // Recording work that needs no spending authority still works.
        Assert.Equal(HttpStatusCode.OK, (await holder.GetAsync($"/api/v1/workspaces/{ws}/logistics")).StatusCode);
    }
}
