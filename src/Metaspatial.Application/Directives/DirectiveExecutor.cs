using System.Diagnostics;
using System.Text.Json;
using Metaspatial.Application.Abstractions;
using Metaspatial.Application.Access;
using Metaspatial.Contracts.Directives;
using Metaspatial.Domain.Directives;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Metaspatial.Application.Directives;

/// <summary>
/// Runs one directive's task graph. Tasks run in dependency order; each attempt has a wall-clock budget, failed
/// attempts are retried up to the task's limit (not for rejections, which retrying cannot fix), and tasks whose
/// dependencies failed are skipped. Every state change is saved and pushed before the next one starts, so the
/// timeline clients see is the real one. Requires a system tenant context for the directive's workspace.
/// </summary>
public sealed class DirectiveExecutor(IAppDbContext db, ITenantContext tenant, IDirectiveNotifier notifier, ILogger<DirectiveExecutor> log,
    TimeProvider time, WorkforceOptimiser optimiser)
{
    public async Task ExecuteAsync(Guid directiveId, CancellationToken ct)
    {
        var directive = await db.Directives.Include(d => d.Tasks).SingleOrDefaultAsync(d => d.Id == directiveId, ct);
        if (directive is null || directive.Status != DirectiveStatus.Queued) return;

        var ws = await db.Workspaces.AsNoTracking().SingleAsync(w => w.Id == tenant.RequireWorkspace(), ct);
        directive.Start(ws.Now(time.GetUtcNow()));
        await SaveAsync(directive, ct);

        var interpretation = JsonSerializer.Deserialize<DirectiveInterpretationDto>(directive.InterpretationJson, DirectiveService.Json)!;
        var run = new WorkforceRun
        {
            Requirements = interpretation.Requirements,
            SimulationTime = directive.SimulationTime,
            Network = await NetworkData.LoadAsync(db, ct),
        };

        var tasks = directive.Tasks.OrderBy(t => t.Sequence).ToList();
        var failed = new HashSet<string>();
        foreach (var task in tasks)
        {
            var blocker = task.DependsOn.FirstOrDefault(failed.Contains);
            if (blocker is not null)
            {
                task.Skip($"Not run: depends on '{blocker}', which did not complete.");
                failed.Add(task.Key);
                await SaveAsync(directive, ct);
                continue;
            }
            if (Workforce.SkipReason(task.Key, run.Requirements) is { } reason)
            {
                task.Skip(reason);
                await SaveAsync(directive, ct);
                continue;
            }
            if (!await RunTaskAsync(directive, task, run, ct)) failed.Add(task.Key);
        }

        var planTask = tasks.Single(t => t.Key == "plan");
        if (planTask.Status == AgentTaskStatus.Succeeded && run.Plan is not null)
        {
            directive.Complete(run.Plan.Headline, JsonSerializer.Serialize(run.Plan, DirectiveService.Json));
        }
        else
        {
            var first = tasks.FirstOrDefault(t => t.Status == AgentTaskStatus.Failed);
            directive.Fail(first is null ? "The workforce did not produce a plan." : $"{first.Agent} agent failed on '{first.Title}': {first.Error}");
        }
        await SaveAsync(directive, ct);
    }

    private async Task<bool> RunTaskAsync(Directive directive, AgentTask task, WorkforceRun run, CancellationToken ct)
    {
        while (true)
        {
            task.Begin();
            await SaveAsync(directive, ct);

            var clock = Stopwatch.StartNew();
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
            budget.CancelAfter(task.BudgetMs);
            try
            {
                var result = task.Key == "optimise"
                    ? await optimiser.RunAsync(run, budget.Token)
                    : await Task.Run(() => Workforce.Run(task.Key, run, budget.Token), budget.Token);
                task.Succeed(result.Summary, JsonSerializer.Serialize(result.Output, DirectiveService.Json), Elapsed(clock));
                await SaveAsync(directive, ct);
                return true;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                var retry = task.FailAttempt($"Exceeded its {task.BudgetMs / 1000.0:0.#} s budget.", Elapsed(clock));
                await SaveAsync(directive, ct);
                if (!retry) return false;
            }
            catch (AgentRejection ex)
            {
                task.FailAttempt(ex.Message, Elapsed(clock), retryable: false);
                await SaveAsync(directive, ct);
                return false;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogError(ex, "Agent task {Task} of {Directive} failed (attempt {Attempt})", task.Key, directive.Number, task.Attempts);
                var retry = task.FailAttempt($"Unexpected error: {ex.Message}", Elapsed(clock));
                await SaveAsync(directive, ct);
                if (!retry) return false;
            }
        }
    }

    private static int Elapsed(Stopwatch clock) => (int)Math.Min(int.MaxValue, clock.ElapsedMilliseconds);

    private async Task SaveAsync(Directive directive, CancellationToken ct)
    {
        await db.SaveChangesAsync(ct);
        await notifier.PublishAsync(directive.WorkspaceId, DirectiveService.ToSummary(directive), ct);
    }

    /// <summary>
    /// After a restart: queued directives are returned for re-queueing; directives that were mid-run are failed,
    /// because their partial in-memory state is gone. Runs across all workspaces (system context).
    /// </summary>
    public static async Task<IReadOnlyList<(Guid WorkspaceId, Guid DirectiveId)>> RecoverAsync(IAppDbContext db, CancellationToken ct)
    {
        var open = await db.Directives.IgnoreQueryFilters().Include(d => d.Tasks)
            .Where(d => d.Status == DirectiveStatus.Queued || d.Status == DirectiveStatus.Running)
            .OrderBy(d => d.SubmittedAt).ToListAsync(ct);
        var requeue = new List<(Guid, Guid)>();
        foreach (var d in open)
        {
            if (d.Status == DirectiveStatus.Queued) { requeue.Add((d.WorkspaceId, d.Id)); continue; }
            foreach (var t in d.Tasks.Where(t => !t.IsFinished)) t.Skip("Not run: the platform restarted during this directive.");
            d.Fail("Interrupted by a platform restart. Submit the directive again to re-run it.");
        }
        await db.SaveChangesAsync(ct);
        return requeue;
    }
}
