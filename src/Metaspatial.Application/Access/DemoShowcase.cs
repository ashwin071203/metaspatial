using Metaspatial.Domain.Access;

namespace Metaspatial.Application.Access;

/// <summary>
/// One-click access to the fictional demo company, for visitors who should explore without an account (a public showcase).
/// Because anyone can then sign in as a demo user, the demo company becomes a shared space: changes that would break it for
/// the next visitor (people, roles, master data, workspace settings, passwords) are withheld. Simulated operations stay
/// available, and the simulation can always be reset to its baseline.
/// </summary>
public sealed class DemoShowcase(bool oneClick)
{
    public const string OrganizationSlug = "southern-electronics";

    public bool OneClick { get; } = oneClick;

    public static readonly IReadOnlySet<string> Withheld = new HashSet<string>
        { Permissions.MembersManage, Permissions.RolesManage, Permissions.MasterDataManage, Permissions.WorkspaceManage };

    public bool IsSharedDemo(string organizationSlug) => OneClick && organizationSlug == OrganizationSlug;
}
