using Metaspatial.Api.Simulation;

namespace Metaspatial.Tests.Api;

public class WorkspacePresenceTests
{
    private sealed class ManualTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public void Idle_time_counts_from_the_last_viewer_leaving()
    {
        var time = new ManualTime();
        var presence = new WorkspacePresence(time);
        var ws = Guid.NewGuid();

        time.Now = time.Now.AddMinutes(3);
        Assert.Equal(TimeSpan.FromMinutes(3), presence.IdleFor(ws)); // never watched: idle since startup

        presence.Join("c1", ws);
        presence.Join("c2", ws);
        time.Now = time.Now.AddMinutes(30);
        Assert.Equal(TimeSpan.Zero, presence.IdleFor(ws));

        presence.Disconnected("c1");
        Assert.Equal(TimeSpan.Zero, presence.IdleFor(ws)); // c2 still watching

        presence.Leave("c2", ws);
        time.Now = time.Now.AddMinutes(7);
        Assert.Equal(TimeSpan.FromMinutes(7), presence.IdleFor(ws));
    }

    [Fact]
    public void Viewers_of_one_workspace_do_not_keep_another_awake()
    {
        var time = new ManualTime();
        var presence = new WorkspacePresence(time);
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        presence.Join("c1", a);
        time.Now = time.Now.AddMinutes(12);
        Assert.Equal(TimeSpan.Zero, presence.IdleFor(a));
        Assert.Equal(TimeSpan.FromMinutes(12), presence.IdleFor(b));
    }
}
