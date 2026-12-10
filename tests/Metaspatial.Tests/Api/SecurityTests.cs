using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Metaspatial.Contracts;
using Metaspatial.Contracts.Admin;
using Metaspatial.Contracts.Auth;
using Metaspatial.Contracts.Inventory;
using Metaspatial.Contracts.Network;

namespace Metaspatial.Tests.Api;

[Collection(ApiCollection.Name)]
public class SecurityTests(ApiFactory api)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

    private static async Task<Guid> WorkspaceOf(HttpClient c) =>
        (await c.GetFromJsonAsync<MeResponse>("/api/v1/auth/me", Json))!.Memberships.Single().WorkspaceId;

    [Fact]
    public async Task Anonymous_requests_are_rejected()
    {
        var director = await api.LoginAsync("director@southern.example");
        var ws = await WorkspaceOf(director);
        var anon = api.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync($"/api/v1/workspaces/{ws}/network")).StatusCode);
    }

    [Fact]
    public async Task One_click_demo_sign_in_is_off_unless_the_server_is_a_showcase()
    {
        var c = api.CreateClient();
        c.DefaultRequestHeaders.Add("X-Metaspatial-Client", "tests");
        var res = await c.PostAsJsonAsync("/api/v1/auth/demo", new DemoSignInRequest("director@southern.example"));
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        Assert.False((await c.GetFromJsonAsync<SystemStatusDto>("/api/v1/system/status", Json))!.DemoOneClick);
    }

    [Fact]
    public async Task Api_responses_carry_security_headers()
    {
        var res = await api.CreateClient().GetAsync("/api/v1/auth/me");
        string Header(string name) => res.Headers.TryGetValues(name, out var v) ? string.Join(",", v) : "";

        Assert.Equal("default-src 'none'; frame-ancestors 'none'", Header("Content-Security-Policy"));
        Assert.Equal("nosniff", Header("X-Content-Type-Options"));
        Assert.Equal("DENY", Header("X-Frame-Options"));
        Assert.Equal("no-referrer", Header("Referrer-Policy"));
        Assert.Equal("same-origin", Header("Cross-Origin-Resource-Policy"));
        Assert.Equal("same-origin", Header("Cross-Origin-Opener-Policy"));
        Assert.Contains("camera=()", Header("Permissions-Policy"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Wrong_password_is_rejected_without_revealing_whether_the_account_exists()
    {
        var c = api.CreateClient();
        c.DefaultRequestHeaders.Add("X-Metaspatial-Client", "tests");
        var known = await c.PostAsJsonAsync("/api/v1/auth/login", new { email = "planner@southern.example", password = "wrong-password-1A!" });
        var unknown = await c.PostAsJsonAsync("/api/v1/auth/login", new { email = "nobody@southern.example", password = "wrong-password-1A!" });
        Assert.Equal(HttpStatusCode.Unauthorized, known.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, unknown.StatusCode);
    }

    [Fact]
    public async Task Users_cannot_read_another_organizations_workspace()
    {
        var southern = await api.LoginAsync("director@southern.example");
        var northwind = await api.LoginAsync("admin@northwind.example");
        var southernWs = await WorkspaceOf(southern);

        foreach (var path in new[] { "network", "overview", "inventory", "admin/members", "audit", "context" })
            Assert.Equal(HttpStatusCode.NotFound, (await northwind.GetAsync($"/api/v1/workspaces/{southernWs}/{path}")).StatusCode);
    }

    [Fact]
    public async Task Tenant_filter_hides_other_tenants_records_even_by_direct_id()
    {
        var southern = await api.LoginAsync("director@southern.example");
        var northwind = await api.LoginAsync("admin@northwind.example");
        var nwWs = await WorkspaceOf(northwind);
        var sWs = await WorkspaceOf(southern);

        // Northwind admin lacks network.read; use the Northwind director instead.
        var nwDirector = await api.LoginAsync("director@northwind.example");
        var nwWarehouse = (await nwDirector.GetFromJsonAsync<NetworkSnapshotDto>($"/api/v1/workspaces/{nwWs}/network", Json))!.Warehouses.Single();

        // Southern director asks for Northwind's warehouse id through their own workspace: must not leak.
        var res = await southern.GetAsync($"/api/v1/workspaces/{sWs}/warehouses/{nwWarehouse.Id}");
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);

        var inventory = await southern.GetFromJsonAsync<PagedResult<InventoryRowDto>>($"/api/v1/workspaces/{sWs}/inventory?pageSize=200", Json);
        Assert.DoesNotContain(inventory!.Items, r => r.Sku.StartsWith("NW-"));
    }

    [Theory]
    [InlineData("viewer@southern.example", "audit", HttpStatusCode.Forbidden)]
    [InlineData("viewer@southern.example", "admin/members", HttpStatusCode.Forbidden)]
    [InlineData("viewer@southern.example", "inventory", HttpStatusCode.OK)]
    [InlineData("admin@southern.example", "finance/summary", HttpStatusCode.Forbidden)]
    [InlineData("admin@southern.example", "master/sites", HttpStatusCode.OK)]
    [InlineData("admin@southern.example", "audit", HttpStatusCode.OK)]
    [InlineData("logistics@southern.example", "network", HttpStatusCode.OK)]
    public async Task Role_permissions_are_enforced_by_the_backend(string email, string path, HttpStatusCode expected)
    {
        var c = await api.LoginAsync(email);
        var ws = await WorkspaceOf(c);
        Assert.Equal(expected, (await c.GetAsync($"/api/v1/workspaces/{ws}/{path}")).StatusCode);
    }

    [Fact]
    public async Task Master_data_can_be_read_by_members_but_changed_only_with_masterdata_manage()
    {
        var viewer = await api.LoginAsync("viewer@southern.example");
        var ws = await WorkspaceOf(viewer);
        Assert.Equal(HttpStatusCode.OK, (await viewer.GetAsync($"/api/v1/workspaces/{ws}/master/products")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await viewer.PostAsJsonAsync($"/api/v1/workspaces/{ws}/master/categories", new { name = "Toys" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsync($"/api/v1/workspaces/{ws}/master/imports/categories",
            new StringContent("name\nToys\n", System.Text.Encoding.UTF8, "text/csv"))).StatusCode);
    }

    [Fact]
    public async Task Denied_access_is_audited()
    {
        var viewer = await api.LoginAsync("viewer@southern.example");
        var ws = await WorkspaceOf(viewer);
        await viewer.GetAsync($"/api/v1/workspaces/{ws}/audit");

        var admin = await api.LoginAsync("admin@southern.example");
        var audit = await admin.GetFromJsonAsync<PagedResult<AuditEventDto>>($"/api/v1/workspaces/{ws}/audit?outcome=Denied", Json);
        Assert.Contains(audit!.Items, a => a.ActorName == "Kavya Iyer" && a.Action == "authorization.denied");
    }

    [Fact]
    public async Task State_changes_without_client_header_are_rejected()
    {
        var c = api.CreateClient();
        var res = await c.PostAsJsonAsync("/api/v1/auth/login", new { email = "admin@southern.example", password = ApiFactory.DemoPassword });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task Admin_can_reassign_roles_with_audit_but_not_their_own()
    {
        var admin = await api.LoginAsync("admin@southern.example");
        var ws = await WorkspaceOf(admin);
        var members = (await admin.GetFromJsonAsync<List<MemberDto>>($"/api/v1/workspaces/{ws}/admin/members", Json))!;
        var roles = (await admin.GetFromJsonAsync<List<RoleDto>>($"/api/v1/workspaces/{ws}/admin/roles", Json))!;
        var self = members.Single(m => m.Email == "admin@southern.example");
        var planner = members.Single(m => m.Email == "planner@southern.example");
        var viewerRole = roles.Single(r => r.Key == "viewer");
        var plannerRole = roles.Single(r => r.Key == "planner");

        var own = await admin.PutAsJsonAsync($"/api/v1/workspaces/{ws}/admin/members/{self.MemberId}/role", new AssignRoleRequest(viewerRole.Id));
        Assert.Equal(HttpStatusCode.Forbidden, own.StatusCode);

        var ok = await admin.PutAsJsonAsync($"/api/v1/workspaces/{ws}/admin/members/{planner.MemberId}/role", new AssignRoleRequest(viewerRole.Id));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var restore = await admin.PutAsJsonAsync($"/api/v1/workspaces/{ws}/admin/members/{planner.MemberId}/role", new AssignRoleRequest(plannerRole.Id));
        Assert.Equal(HttpStatusCode.OK, restore.StatusCode);

        var audit = await admin.GetFromJsonAsync<PagedResult<AuditEventDto>>($"/api/v1/workspaces/{ws}/audit?action=member.role", Json);
        Assert.Contains(audit!.Items, a => a.Before!.Contains("planner") && a.After!.Contains("viewer"));
    }

    [Fact]
    public async Task Roles_from_another_organization_cannot_be_assigned()
    {
        var nwAdmin = await api.LoginAsync("admin@northwind.example");
        var nwWs = await WorkspaceOf(nwAdmin);
        var foreignRole = (await nwAdmin.GetFromJsonAsync<List<RoleDto>>($"/api/v1/workspaces/{nwWs}/admin/roles", Json))!.First(r => r.Key == "director");

        var admin = await api.LoginAsync("admin@southern.example");
        var ws = await WorkspaceOf(admin);
        var planner = (await admin.GetFromJsonAsync<List<MemberDto>>($"/api/v1/workspaces/{ws}/admin/members", Json))!.Single(m => m.Email == "planner@southern.example");
        var res = await admin.PutAsJsonAsync($"/api/v1/workspaces/{ws}/admin/members/{planner.MemberId}/role", new AssignRoleRequest(foreignRole.Id));
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
    }

    [Fact]
    public async Task Administrator_role_cannot_be_edited_to_prevent_lockout()
    {
        var admin = await api.LoginAsync("admin@southern.example");
        var ws = await WorkspaceOf(admin);
        var adminRole = (await admin.GetFromJsonAsync<List<RoleDto>>($"/api/v1/workspaces/{ws}/admin/roles", Json))!.Single(r => r.Key == "admin");
        var res = await admin.PutAsJsonAsync($"/api/v1/workspaces/{ws}/admin/roles/{adminRole.Id}", new UpdateRoleRequest([], 0));
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
    }
}
