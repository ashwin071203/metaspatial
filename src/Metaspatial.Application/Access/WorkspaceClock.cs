using Metaspatial.Application.Abstractions;
using Metaspatial.Domain.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace Metaspatial.Application.Access;

/// <summary>The time a workspace's operations are recorded against.</summary>
public sealed record WorkspaceTime(bool IsLive, DateTimeOffset Now, DateTimeOffset CreatedAt);

/// <summary>
/// Real time in a live workspace, the simulation clock in a simulated one. Services that record or evaluate operations ask
/// this rather than reading the simulation clock, so live records carry real timestamps.
/// </summary>
public sealed class WorkspaceClock(IAppDbContext db, ITenantContext tenant, TimeProvider time)
{
    public async Task<WorkspaceTime> GetAsync(CancellationToken ct)
    {
        var wsId = tenant.RequireWorkspace();
        var w = await db.Workspaces.AsNoTracking().Where(x => x.Id == wsId)
            .Select(x => new { x.Mode, x.SimulationTime, x.CreatedAt }).SingleAsync(ct);
        var live = w.Mode == WorkspaceMode.Live;
        return new WorkspaceTime(live, live ? time.GetUtcNow() : w.SimulationTime, w.CreatedAt);
    }

    /// <summary>The live clock, refusing in a simulated workspace (whose stock, orders and shipments the simulation drives).</summary>
    public async Task<WorkspaceTime> RequireLiveAsync(CancellationToken ct)
    {
        var t = await GetAsync(ct);
        if (!t.IsLive)
            throw new Domain.Common.DomainException("This is a simulated workspace: its stock, orders and shipments are driven by the simulation. Record real operations in a live workspace.");
        return t;
    }

    public DateTimeOffset UtcNow => time.GetUtcNow();
}
