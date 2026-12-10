using System.Diagnostics;
using Metaspatial.Api.Security;
using Metaspatial.Application.Access;
using Metaspatial.Application.Simulation;
using Metaspatial.Contracts.Simulation;
using Metaspatial.Domain.Access;
using Metaspatial.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace Metaspatial.Api.Simulation;

/// <summary>
/// Live channel for a workspace. Joining requires membership (re-checked on every join); the activity feed
/// (stock and shipment events) additionally requires network.read and directive progress requires agents.read,
/// mirroring the REST endpoints.
/// </summary>
[Authorize]
public sealed class WorkspaceHub(AccessService access, WorkspacePresence presence) : Hub
{
    public const string Path = "/api/v1/hubs/workspace";
    public static string StateGroup(Guid workspaceId) => $"ws:{workspaceId}:state";
    public static string EventsGroup(Guid workspaceId) => $"ws:{workspaceId}:events";
    public static string AgentsGroup(Guid workspaceId) => $"ws:{workspaceId}:agents";

    /// <summary>Returns the permissions that apply to this subscription so the client knows what it will receive.</summary>
    public async Task<bool> JoinWorkspace(Guid workspaceId)
    {
        var userId = Context.User?.GetUserId() ?? throw new HubException("Not authenticated.");
        var resolved = await access.ResolveAsync(userId, workspaceId, Context.ConnectionAborted)
                       ?? throw new HubException("Workspace not found.");
        await Groups.AddToGroupAsync(Context.ConnectionId, StateGroup(workspaceId));
        presence.Join(Context.ConnectionId, workspaceId);
        var events = resolved.Permissions.Contains(Permissions.NetworkRead);
        if (events) await Groups.AddToGroupAsync(Context.ConnectionId, EventsGroup(workspaceId));
        if (resolved.Permissions.Contains(Permissions.AgentsRead)) await Groups.AddToGroupAsync(Context.ConnectionId, AgentsGroup(workspaceId));
        return events;
    }

    public async Task LeaveWorkspace(Guid workspaceId)
    {
        await Groups.RemoveFromGroupAsync(Context.ConnectionId, StateGroup(workspaceId));
        presence.Leave(Context.ConnectionId, workspaceId);
        await Groups.RemoveFromGroupAsync(Context.ConnectionId, EventsGroup(workspaceId));
        await Groups.RemoveFromGroupAsync(Context.ConnectionId, AgentsGroup(workspaceId));
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        presence.Disconnected(Context.ConnectionId);
        return base.OnDisconnectedAsync(exception);
    }
}

public sealed class SignalRSimulationNotifier(IHubContext<WorkspaceHub> hub) : ISimulationNotifier
{
    public async Task PublishAsync(Guid workspaceId, SimulationTickDto tick, CancellationToken ct)
    {
        // Members without network.read get the clock only; everyone else also gets the events.
        await hub.Clients.Group(WorkspaceHub.StateGroup(workspaceId)).SendAsync("clock", tick.State, ct);
        if (tick.Events.Count > 0) await hub.Clients.Group(WorkspaceHub.EventsGroup(workspaceId)).SendAsync("events", tick.Events, ct);
    }
}

/// <summary>
/// Advances every running workspace once per real second, and pauses any that nobody has watched for
/// Simulation:AutoPauseMinutes (default 10). Assumes a single API instance (see ARCHITECTURE.md).
/// </summary>
public sealed class SimulationHost(IServiceScopeFactory scopes, WorkspacePresence presence, IConfiguration config, ILogger<SimulationHost> log)
    : BackgroundService
{
    private readonly TimeSpan autoPauseAfter = TimeSpan.FromMinutes(Math.Max(1, config.GetValue("Simulation:AutoPauseMinutes", 10)));

    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MaxCatchUp = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        var clock = Stopwatch.StartNew();
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            // Real elapsed time, capped so a stalled process does not jump the simulation forward.
            var elapsed = clock.Elapsed > MaxCatchUp ? MaxCatchUp : clock.Elapsed;
            clock.Restart();
            try
            {
                List<Guid> running;
                await using (var scope = scopes.CreateAsyncScope())
                    running = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Workspaces
                        .Where(w => w.SimulationRunning).Select(w => w.Id).ToListAsync(stoppingToken);

                foreach (var id in running)
                {
                    await using var scope = scopes.CreateAsyncScope();
                    scope.ServiceProvider.GetRequiredService<TenantContext>().SetSystemWorkspace(id, "simulation-engine");
                    var service = scope.ServiceProvider.GetRequiredService<SimulationService>();
                    try
                    {
                        if (presence.IdleFor(id) >= autoPauseAfter)
                            await service.AutoPauseAsync($"Nobody had this workspace open for {autoPauseAfter.TotalMinutes:0} minutes.", stoppingToken);
                        else
                            await service.TickAsync(elapsed, stoppingToken);
                    }
                    catch (DbUpdateConcurrencyException) { log.LogDebug("Simulation tick for {Workspace} skipped: concurrent change", id); }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { log.LogError(ex, "Simulation tick failed"); }
        }
    }
}
