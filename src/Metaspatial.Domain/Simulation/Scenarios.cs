using Metaspatial.Domain.Common;
using Metaspatial.Domain.Inventory;

namespace Metaspatial.Domain.Simulation;

public enum DisruptionKind { LaneClosure, SupplierDelay, DemandSpike }

/// <summary>
/// A disruption as the engine sees it: what is affected, and the half-open window [StartsAt, EndsAt) in simulation time.
/// Used both for disruptions injected into the live simulation and for those in a scenario branch.
/// </summary>
public sealed record DisruptionWindow(Guid Id, DisruptionKind Kind, DateTimeOffset StartsAt, DateTimeOffset EndsAt, Guid? LaneId, Guid? WarehouseId,
    string? Category, decimal Percent, string Label)
{
    public bool ActiveAt(DateTimeOffset t) => StartsAt <= t && t < EndsAt;

    public static void Validate(DisruptionKind kind, Guid? laneId, decimal percent, DateTimeOffset startsAt, DateTimeOffset endsAt)
    {
        if (endsAt <= startsAt) throw new DomainException("A disruption must end after it starts.");
        if (endsAt - startsAt > TimeSpan.FromDays(30)) throw new DomainException("A disruption can last at most 30 days.");
        if (kind == DisruptionKind.LaneClosure && laneId is null) throw new DomainException("A lane closure needs a lane.");
        if (kind == DisruptionKind.DemandSpike && percent is < 5 or > 300) throw new DomainException("A demand spike must be between +5% and +300%.");
    }
}

/// <summary>A disruption injected into a workspace's live simulation.</summary>
public sealed class Disruption : Entity, IWorkspaceScoped
{
    public const int MaxLabelLength = 160;
    private Disruption() { }

    public Disruption(Guid workspaceId, DisruptionKind kind, Guid? laneId, Guid? warehouseId, string? category, decimal percent,
        DateTimeOffset startsAt, DateTimeOffset endsAt, string label, string? note, Guid createdByUserId, string createdByName, Guid? scenarioId)
    {
        DisruptionWindow.Validate(kind, laneId, percent, startsAt, endsAt);
        WorkspaceId = workspaceId;
        Kind = kind;
        LaneId = laneId;
        WarehouseId = warehouseId;
        Category = category;
        Percent = percent;
        StartsAt = startsAt;
        EndsAt = endsAt;
        Label = label.Length > MaxLabelLength ? label[..MaxLabelLength] : label;
        Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        CreatedByUserId = createdByUserId;
        CreatedByName = createdByName;
        CreatedAt = DateTimeOffset.UtcNow;
        ScenarioId = scenarioId;
    }

    public Guid WorkspaceId { get; private set; }
    public DisruptionKind Kind { get; private set; }
    public Guid? LaneId { get; private set; }
    public Guid? WarehouseId { get; private set; }
    public string? Category { get; private set; }
    public decimal Percent { get; private set; }
    public DateTimeOffset StartsAt { get; private set; }
    public DateTimeOffset EndsAt { get; private set; }
    public string Label { get; private set; } = "";
    public string? Note { get; private set; }
    public Guid CreatedByUserId { get; private set; }
    public string CreatedByName { get; private set; } = "";
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? CancelledAt { get; private set; }
    /// <summary>The scenario it was injected from, if any.</summary>
    public Guid? ScenarioId { get; private set; }

    /// <summary>Ends the disruption at the given simulation time (or removes its effect entirely if it had not started).</summary>
    public void Cancel(DateTimeOffset simulationTime)
    {
        if (CancelledAt is not null || EndsAt <= simulationTime) throw new DomainException("This disruption is already over.");
        CancelledAt = simulationTime;
        EndsAt = simulationTime > StartsAt ? simulationTime : StartsAt;
    }

    public DisruptionWindow ToWindow() => new(Id, Kind, StartsAt, EndsAt, LaneId, WarehouseId, Category, Percent, Label);
}

/// <summary>A named, self-contained snapshot of the live simulation that can be restored (and replayed from) later.</summary>
public sealed class SimulationCheckpoint : Entity, IWorkspaceScoped
{
    public const int MaxNameLength = 80;
    private SimulationCheckpoint() { }

    public SimulationCheckpoint(Guid workspaceId, string name, string? note, DateTimeOffset simulationTime, string payload, int positions, int openShipments, int disruptions,
        Guid createdByUserId, string createdByName)
    {
        name = name?.Trim() ?? "";
        if (name.Length is 0 or > MaxNameLength) throw new DomainException($"A checkpoint needs a name of up to {MaxNameLength} characters.");
        WorkspaceId = workspaceId;
        Name = name;
        Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        SimulationTime = simulationTime;
        Payload = payload;
        Positions = positions;
        OpenShipments = openShipments;
        Disruptions = disruptions;
        CreatedByUserId = createdByUserId;
        CreatedByName = createdByName;
        CreatedAt = DateTimeOffset.UtcNow;
    }

    public Guid WorkspaceId { get; private set; }
    public string Name { get; private set; } = "";
    public string? Note { get; private set; }
    public DateTimeOffset SimulationTime { get; private set; }
    public string Payload { get; private set; } = "";
    public int Positions { get; private set; }
    public int OpenShipments { get; private set; }
    public int Disruptions { get; private set; }
    public Guid CreatedByUserId { get; private set; }
    public string CreatedByName { get; private set; } = "";
    public DateTimeOffset CreatedAt { get; private set; }
}

public enum ScenarioStatus { Completed, Failed }

/// <summary>
/// A what-if run: from a starting state (now, or a checkpoint), the network is simulated twice over the horizon —
/// once as it is (control) and once with the scenario's disruptions — and the two worlds are compared.
/// </summary>
public sealed class Scenario : Entity, IWorkspaceScoped
{
    public const int MaxNameLength = 100;
    public const int MaxHorizonDays = 14;
    private Scenario() { }

    public Scenario(Guid workspaceId, string number, string name, string? description, Guid? checkpointId, string startLabel, DateTimeOffset startTime,
        int horizonDays, string disruptionsJson, Guid createdByUserId, string createdByName)
    {
        name = name?.Trim() ?? "";
        if (name.Length is 0 or > MaxNameLength) throw new DomainException($"A scenario needs a name of up to {MaxNameLength} characters.");
        if (horizonDays is < 1 or > MaxHorizonDays) throw new DomainException($"The horizon must be between 1 and {MaxHorizonDays} days.");
        WorkspaceId = workspaceId;
        Number = number;
        Name = name;
        Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        CheckpointId = checkpointId;
        StartLabel = startLabel;
        StartTime = startTime;
        HorizonDays = horizonDays;
        DisruptionsJson = disruptionsJson;
        CreatedByUserId = createdByUserId;
        CreatedByName = createdByName;
        CreatedAt = DateTimeOffset.UtcNow;
    }

    public Guid WorkspaceId { get; private set; }
    public string Number { get; private set; } = "";
    public string Name { get; private set; } = "";
    public string? Description { get; private set; }
    public Guid? CheckpointId { get; private set; }
    public string StartLabel { get; private set; } = "";
    public DateTimeOffset StartTime { get; private set; }
    public int HorizonDays { get; private set; }
    public string DisruptionsJson { get; private set; } = "[]";
    public ScenarioStatus Status { get; private set; }
    public string? ResultJson { get; private set; }
    public string? Error { get; private set; }
    public int LostUnitsControl { get; private set; }
    public int LostUnitsVariant { get; private set; }
    public decimal LostMarginDelta { get; private set; }
    public int RunMs { get; private set; }
    public Guid CreatedByUserId { get; private set; }
    public string CreatedByName { get; private set; } = "";
    public DateTimeOffset CreatedAt { get; private set; }

    public void Complete(string resultJson, int lostControl, int lostVariant, decimal lostMarginDelta, int runMs)
    {
        Status = ScenarioStatus.Completed;
        ResultJson = resultJson;
        LostUnitsControl = lostControl;
        LostUnitsVariant = lostVariant;
        LostMarginDelta = lostMarginDelta;
        RunMs = runMs;
    }

    public void Fail(string error, int runMs)
    {
        Status = ScenarioStatus.Failed;
        Error = error.Length > 500 ? error[..500] : error;
        RunMs = runMs;
    }
}
