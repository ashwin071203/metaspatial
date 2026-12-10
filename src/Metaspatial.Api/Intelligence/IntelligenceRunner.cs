using System.Threading.Channels;
using Metaspatial.Application.Access;
using Metaspatial.Application.Intelligence;
using Metaspatial.Infrastructure.Persistence;

namespace Metaspatial.Api.Intelligence;

/// <summary>
/// In-process worker for forecast runs, one at a time in submission order. On start-up, queued runs are re-queued and runs that
/// were interrupted are marked failed with the reason. A run that fails records its error on the run (it is never dropped).
/// Assumes a single API instance, like the directive runner (ADR 18).
/// </summary>
public sealed class IntelligenceRunner(IServiceScopeFactory scopes, TimeProvider time, ILogger<IntelligenceRunner> log) : BackgroundService, IIntelligenceQueue
{
    private readonly Channel<(Guid WorkspaceId, Guid RunId)> queue =
        Channel.CreateUnbounded<(Guid, Guid)>(new UnboundedChannelOptions { SingleReader = true });

    public ValueTask EnqueueForecastAsync(Guid workspaceId, Guid runId, CancellationToken ct) => queue.Writer.WriteAsync((workspaceId, runId), ct);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            foreach (var item in await ForecastService.RecoverAsync(scope.ServiceProvider.GetRequiredService<AppDbContext>(), time.GetUtcNow(), stoppingToken))
                await queue.Writer.WriteAsync(item, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
        catch (Exception ex) { log.LogError(ex, "Forecast recovery failed"); }

        await foreach (var (workspaceId, runId) in queue.Reader.ReadAllAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                scope.ServiceProvider.GetRequiredService<TenantContext>().SetSystemWorkspace(workspaceId, "intelligence");
                await scope.ServiceProvider.GetRequiredService<ForecastService>().ExecuteAsync(runId, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { log.LogError(ex, "Forecast run {Run} could not be executed", runId); }
        }
    }
}
