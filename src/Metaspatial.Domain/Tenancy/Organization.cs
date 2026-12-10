using Metaspatial.Domain.Common;

namespace Metaspatial.Domain.Tenancy;

public sealed class Organization : Entity
{
    private Organization() { }

    public Organization(string name, string slug)
    {
        Name = name;
        Slug = slug;
        CreatedAt = DateTimeOffset.UtcNow;
    }

    public string Name { get; private set; } = "";
    public string Slug { get; private set; } = "";
    public DateTimeOffset CreatedAt { get; private set; }
    public List<Workspace> Workspaces { get; private set; } = [];
}

/// <summary>
/// Live workspaces hold a real business's records and follow real time; stock changes only through recorded events.
/// Simulated workspaces (the opt-in demo) run on a simulation clock that generates demand and movements.
/// </summary>
public enum WorkspaceMode { Live, Simulated }

public sealed class Workspace : Entity
{
    private Workspace() { }

    public Workspace(Guid organizationId, string name, string slug, DateTimeOffset simulationTime, string currency = "INR",
        WorkspaceMode mode = WorkspaceMode.Live)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new DomainException("Workspace name is required.");
        Mode = mode;
        OrganizationId = organizationId;
        Name = name;
        Slug = slug;
        Currency = currency;
        SimulationTime = simulationTime;
        CreatedAt = DateTimeOffset.UtcNow;
    }

    public Guid OrganizationId { get; private set; }
    public Organization? Organization { get; private set; }
    public string Name { get; private set; } = "";
    public string Slug { get; private set; } = "";
    public string Currency { get; private set; } = "INR";
    public WorkspaceMode Mode { get; private set; } = WorkspaceMode.Live;
    public bool IsLive => Mode == WorkspaceMode.Live;

    /// <summary>All operational data in a workspace is simulated; this is the simulation's current clock.</summary>
    public DateTimeOffset SimulationTime { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>Whether the background simulation host is advancing this workspace's clock.</summary>
    public bool SimulationRunning { get; private set; }

    /// <summary>Simulated seconds that pass per real second while running.</summary>
    public int SimulationSpeed { get; private set; } = DefaultSpeed;

    public const int DefaultSpeed = 600;
    public static readonly IReadOnlyList<int> AllowedSpeeds = [60, 600, 3600, 14400];

    public void StartSimulation(int? speed = null)
    {
        RequireSimulated();
        if (speed is { } s) SetSimulationSpeed(s);
        SimulationRunning = true;
    }

    public void PauseSimulation() => SimulationRunning = false;

    public void SetSimulationSpeed(int speed)
    {
        if (!AllowedSpeeds.Contains(speed)) throw new DomainException($"Simulation speed must be one of {string.Join(", ", AllowedSpeeds)}.");
        SimulationSpeed = speed;
    }

    /// <summary>The clock only moves forward, except through an explicit reset to a recorded baseline.</summary>
    public void AdvanceClock(DateTimeOffset to)
    {
        RequireSimulated();
        if (to < SimulationTime) throw new DomainException("The simulation clock cannot move backwards.");
        SimulationTime = to;
    }

    public void ResetClock(DateTimeOffset baselineTime)
    {
        RequireSimulated();
        SimulationRunning = false;
        SimulationTime = baselineTime;
    }

    /// <summary>The time operations are recorded against: real time in a live workspace, the simulation clock otherwise.</summary>
    public DateTimeOffset Now(DateTimeOffset utcNow) => IsLive ? utcNow : SimulationTime;

    private void RequireSimulated()
    {
        if (IsLive) throw new DomainException("This workspace records real operations and follows real time; it has no simulation clock.");
    }

    public void Rename(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new DomainException("Workspace name is required.");
        Name = name.Trim();
    }
}
