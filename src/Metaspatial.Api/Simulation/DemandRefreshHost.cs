using Metaspatial.Application.Access;
using Metaspatial.Application.Inventory;
using Metaspatial.Domain.Tenancy;
using Metaspatial.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Metaspatial.Api.Simulation;

/// <summary>
/// Keeps live demand rates current as days pass: a sale drops out of the trailing window even when nothing new is recorded,
/// so every live workspace's rates are recomputed shortly after start-up and then hourly.
/// </summary>
public sealed class DemandRefreshHost(IServiceScopeFactory scopes, TimeProvider time, ILogger<DemandRefreshHost> log) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken); }
        catch (OperationCanceledException) { return; }
        using var timer = new PeriodicTimer(Interval);
        do
        {
            try
            {
                List<Guid> live;
                await using (var scope = scopes.CreateAsyncScope())
                    live = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Workspaces
                        .Where(w => w.Mode == WorkspaceMode.Live).Select(w => w.Id).ToListAsync(stoppingToken);
                foreach (var id in live)
                {
                    await using var scope = scopes.CreateAsyncScope();
                    scope.ServiceProvider.GetRequiredService<TenantContext>().SetSystemWorkspace(id, "demand-refresh");
                    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                    var balances = await db.InventoryBalances.ToListAsync(stoppingToken);
                    await StockLedger.RefreshDemandAsync(db, balances, time.GetUtcNow(), stoppingToken);
                    try { await db.SaveChangesAsync(stoppingToken); }
                    catch (DbUpdateConcurrencyException) { log.LogDebug("Demand refresh for {Workspace} skipped: concurrent change", id); }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { log.LogError(ex, "Demand refresh failed"); }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
