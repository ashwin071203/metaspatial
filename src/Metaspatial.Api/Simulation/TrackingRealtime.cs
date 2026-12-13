using Metaspatial.Application.Operations;
using Metaspatial.Contracts.Tracking;
using Microsoft.AspNetCore.SignalR;

namespace Metaspatial.Api.Simulation;

/// <summary>Positions go to the same members who receive shipment events (network.read).</summary>
public sealed class SignalRTrackingNotifier(IHubContext<WorkspaceHub> hub) : ITrackingNotifier
{
    public Task PublishAsync(Guid workspaceId, PositionUpdateDto update, CancellationToken ct) =>
        hub.Clients.Group(WorkspaceHub.EventsGroup(workspaceId)).SendAsync("position", update, ct);
}

/// <summary>Deletes drivers' locations once they are older than Tracking:RetentionDays, shortly after start-up and then hourly.</summary>
public sealed class TrackingRetentionHost(IServiceScopeFactory scopes, ILogger<TrackingRetentionHost> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(45), stoppingToken);
            using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
            do
            {
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    var deleted = await scope.ServiceProvider.GetRequiredService<TrackingService>().PurgeAsync(stoppingToken);
                    if (deleted > 0) log.LogInformation("Deleted {Count} vehicle positions past the retention period", deleted);
                }
                catch (Exception ex) when (ex is not OperationCanceledException) { log.LogError(ex, "Vehicle position clean-up failed"); }
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) { }
    }
}
