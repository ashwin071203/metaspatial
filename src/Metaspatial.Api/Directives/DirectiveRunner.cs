using System.Threading.Channels;
using Metaspatial.Api.Simulation;
using Metaspatial.Application.Access;
using Metaspatial.Application.Directives;
using Metaspatial.Application.Proposals;
using Metaspatial.Contracts.Proposals;
using Metaspatial.Contracts.Directives;
using Metaspatial.Infrastructure.Persistence;
using Microsoft.AspNetCore.SignalR;

namespace Metaspatial.Api.Directives;

/// <summary>
/// In-process queue and worker for the AI workforce. Directives run one at a time in submission order; on start-up,
/// queued directives are re-queued and interrupted ones are failed (see DirectiveExecutor.RecoverAsync).
/// Assumes a single API instance, like the simulation host.
/// </summary>
public sealed class DirectiveRunner(IServiceScopeFactory scopes, ILogger<DirectiveRunner> log) : BackgroundService, IDirectiveQueue
{
    private readonly Channel<(Guid WorkspaceId, Guid DirectiveId)> queue =
        Channel.CreateUnbounded<(Guid, Guid)>(new UnboundedChannelOptions { SingleReader = true });

    public ValueTask EnqueueAsync(Guid workspaceId, Guid directiveId, CancellationToken ct) => queue.Writer.WriteAsync((workspaceId, directiveId), ct);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            foreach (var item in await DirectiveExecutor.RecoverAsync(scope.ServiceProvider.GetRequiredService<AppDbContext>(), stoppingToken))
                await queue.Writer.WriteAsync(item, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
        catch (Exception ex) { log.LogError(ex, "Directive recovery failed"); }

        await foreach (var (workspaceId, directiveId) in queue.Reader.ReadAllAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                scope.ServiceProvider.GetRequiredService<TenantContext>().SetSystemWorkspace(workspaceId, "ai-workforce");
                await scope.ServiceProvider.GetRequiredService<DirectiveExecutor>().ExecuteAsync(directiveId, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { log.LogError(ex, "Directive {Directive} could not be run", directiveId); }
        }
    }
}

public sealed class SignalRDirectiveNotifier(IHubContext<WorkspaceHub> hub) : IDirectiveNotifier
{
    public Task PublishAsync(Guid workspaceId, DirectiveSummaryDto directive, CancellationToken ct) =>
        hub.Clients.Group(WorkspaceHub.AgentsGroup(workspaceId)).SendAsync("directive", directive, ct);
}

public sealed class SignalRProposalNotifier(IHubContext<WorkspaceHub> hub) : IProposalNotifier
{
    public Task PublishAsync(Guid workspaceId, ProposalSummaryDto proposal, CancellationToken ct) =>
        hub.Clients.Group(WorkspaceHub.AgentsGroup(workspaceId)).SendAsync("proposal", proposal, ct);
}
