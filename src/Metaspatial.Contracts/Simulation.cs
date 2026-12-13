namespace Metaspatial.Contracts.Simulation;

/// <summary>Speed is simulated seconds per real second.</summary>
public sealed record SimulationStateDto(DateTimeOffset SimulationTime, bool Running, int Speed, IReadOnlyList<int> AllowedSpeeds,
    DateTimeOffset? BaselineTime, bool IsLive = false);

public sealed record SimulationEventDto(Guid Id, DateTimeOffset OccurredAt, string Kind, string Severity, string Title, string? Detail,
    Guid? WarehouseId, Guid? ShipmentId, Guid? ProductId);

/// <summary>Pushed to connected clients whenever the clock moves or is controlled.</summary>
public sealed record SimulationTickDto(SimulationStateDto State, IReadOnlyList<SimulationEventDto> Events);

/// <summary>action: play | pause | step | reset. Speed is optional for play, and may be sent alone with action "speed".</summary>
public sealed record SimulationControlRequest(string Action, int? Speed = null, int? StepMinutes = null);
