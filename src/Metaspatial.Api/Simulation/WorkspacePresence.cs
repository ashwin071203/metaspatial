using System.Collections.Concurrent;

namespace Metaspatial.Api.Simulation;

/// <summary>
/// Tracks which workspaces have live viewers (hub connections) in this process, so the simulation host can pause
/// a clock that nobody is watching instead of letting a shared simulation drift on unattended.
/// </summary>
public sealed class WorkspacePresence(TimeProvider time)
{
    private readonly ConcurrentDictionary<string, Guid[]> byConnection = new();
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> lastSeen = new();
    private readonly DateTimeOffset startedAt = time.GetUtcNow();

    public void Join(string connectionId, Guid workspaceId)
    {
        byConnection.AddOrUpdate(connectionId, [workspaceId], (_, cur) => cur.Contains(workspaceId) ? cur : [.. cur, workspaceId]);
        lastSeen[workspaceId] = time.GetUtcNow();
    }

    public void Leave(string connectionId, Guid workspaceId)
    {
        byConnection.AddOrUpdate(connectionId, [], (_, cur) => cur.Where(w => w != workspaceId).ToArray());
        lastSeen[workspaceId] = time.GetUtcNow();
    }

    public void Disconnected(string connectionId)
    {
        if (!byConnection.TryRemove(connectionId, out var workspaces)) return;
        foreach (var w in workspaces) lastSeen[w] = time.GetUtcNow();
    }

    /// <summary>How long a workspace has had no viewers; zero while anyone is connected.</summary>
    public TimeSpan IdleFor(Guid workspaceId)
    {
        if (byConnection.Values.Any(ws => ws.Contains(workspaceId))) return TimeSpan.Zero;
        return time.GetUtcNow() - lastSeen.GetValueOrDefault(workspaceId, startedAt);
    }
}
