namespace Metaspatial.Contracts.Scenarios;

/// <summary>
/// A disruption relative to a starting point. Kind: LaneClosure (needs LaneId) | SupplierDelay (optional hub WarehouseId) |
/// DemandSpike (Percent, optional WarehouseId and Category). Times are hours after the start.
/// </summary>
public sealed record DisruptionSpecDto(string Kind, Guid? LaneId, Guid? WarehouseId, string? Category, decimal? Percent, double StartHours,
    double DurationHours, string? Label = null);

/// <summary>A disruption at absolute simulation times, as applied.</summary>
public sealed record DisruptionDto(Guid Id, string Kind, string Label, Guid? LaneId, Guid? WarehouseId, string? Category, decimal Percent,
    DateTimeOffset StartsAt, DateTimeOffset EndsAt);

public sealed record LiveDisruptionDto(Guid Id, string Kind, string Label, Guid? LaneId, Guid? WarehouseId, string? Category, decimal Percent,
    DateTimeOffset StartsAt, DateTimeOffset EndsAt, string Status, string? Note, string CreatedBy, DateTimeOffset CreatedAt, Guid? ScenarioId,
    bool CanCancel);

public sealed record InjectDisruptionsRequest(IReadOnlyList<DisruptionSpecDto> Disruptions, string? Note = null);

public sealed record CheckpointDto(Guid Id, string Name, string? Note, DateTimeOffset SimulationTime, int Positions, int OpenShipments,
    int Disruptions, string CreatedBy, DateTimeOffset CreatedAt);

public sealed record CaptureCheckpointRequest(string Name, string? Note = null);

/// <summary>Start from the live state now (CheckpointId null) or from a saved checkpoint.</summary>
public sealed record CreateScenarioRequest(string Name, string? Description, Guid? CheckpointId, int HorizonDays,
    IReadOnlyList<DisruptionSpecDto> Disruptions);

public sealed record ScenarioSummaryDto(Guid Id, string Number, string Name, string? Description, string Status, string StartLabel,
    DateTimeOffset StartTime, int HorizonDays, int DisruptionCount, int LostUnitsControl, int LostUnitsVariant, decimal LostMarginDelta,
    string CreatedBy, DateTimeOffset CreatedAt, int RunMs);

public sealed record ScenarioDetailDto(ScenarioSummaryDto Scenario, IReadOnlyList<DisruptionDto> Disruptions, ScenarioResultDto? Result,
    string? Error, bool CanInject);

public sealed record ScenarioResultDto(DateTimeOffset Start, DateTimeOffset End, IReadOnlyList<ScenarioSiteDto> Sites,
    WorldResultDto Control, WorldResultDto Variant);

public sealed record ScenarioSiteDto(Guid Id, string Code, string Name, string Kind);

public sealed record WorldResultDto(WorldKpisDto Kpis, IReadOnlyList<DaySnapshotDto> Days, IReadOnlyList<WorldEventDto> Events);

public sealed record WorldKpisDto(int DemandUnits, int ServedUnits, int LostUnits, decimal FillRate, decimal LostRevenue, decimal LostMargin,
    int StockoutEvents, int ShipmentsDelivered, int ShipmentsDelayed, int LinehaulsHeld, int ReceiptsMissed, decimal EndInventoryValue);

/// <summary>State at the end of day N (day 0 is the start). Demand figures are for that day.</summary>
public sealed record DaySnapshotDto(int Day, DateTimeOffset At, int Demand, int Served, int Lost, IReadOnlyList<SiteDayDto> Sites,
    IReadOnlyList<LaneDayDto> Lanes);

public sealed record SiteDayDto(Guid WarehouseId, decimal Utilization, int Available, int Critical, int Stockouts, string Health, int LostUnits);

public sealed record LaneDayDto(Guid LaneId, int InTransit, bool Closed);

public sealed record WorldEventDto(DateTimeOffset At, string Kind, string Severity, string Title, string? Detail, Guid? WarehouseId);
