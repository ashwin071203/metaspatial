using Metaspatial.Domain.Common;

namespace Metaspatial.Domain.Simulation;

public enum SimulationEventKind
{
    ShipmentDeparted, ShipmentShortShipped, ShipmentCancelled, ShipmentDelivered, SupplierReceipt, StockLow, StockCritical, Stockout, ClockReset,
    NoVehicleAvailable, AutoPaused, ProposalExecuted,
    DisruptionStarted, DisruptionEnded, ShipmentDelayed, ShipmentHeld, SupplierReceiptMissed, LinehaulHeld, CheckpointRestored,
    ShipmentPlanned,
}
public enum EventSeverity { Info, Warning, Critical }

/// <summary>Something that happened inside the simulated network, stamped with simulation time.</summary>
public sealed class SimulationEvent : Entity, IWorkspaceScoped
{
    private SimulationEvent() { }

    public SimulationEvent(Guid workspaceId, DateTimeOffset occurredAt, SimulationEventKind kind, EventSeverity severity, string title,
        string? detail = null, Guid? warehouseId = null, Guid? shipmentId = null, Guid? productId = null)
    {
        WorkspaceId = workspaceId;
        OccurredAt = occurredAt;
        Kind = kind;
        Severity = severity;
        Title = title.Length > 200 ? title[..200] : title;
        Detail = detail is { Length: > 500 } ? detail[..500] : detail;
        WarehouseId = warehouseId;
        ShipmentId = shipmentId;
        ProductId = productId;
    }

    public Guid WorkspaceId { get; private set; }
    public DateTimeOffset OccurredAt { get; private set; }
    public SimulationEventKind Kind { get; private set; }
    public EventSeverity Severity { get; private set; }
    public string Title { get; private set; } = "";
    public string? Detail { get; private set; }
    public Guid? WarehouseId { get; private set; }
    public Guid? ShipmentId { get; private set; }
    public Guid? ProductId { get; private set; }
}

/// <summary>Snapshot of a workspace's mutable operational state, used to reset the simulation.</summary>
public sealed class SimulationBaseline : Entity, IWorkspaceScoped
{
    private SimulationBaseline() { }

    public SimulationBaseline(Guid workspaceId, DateTimeOffset simulationTime, string payload)
    {
        WorkspaceId = workspaceId;
        SimulationTime = simulationTime;
        Payload = payload;
        CapturedAt = DateTimeOffset.UtcNow;
    }

    public Guid WorkspaceId { get; private set; }
    public DateTimeOffset SimulationTime { get; private set; }
    public DateTimeOffset CapturedAt { get; private set; }
    public string Payload { get; private set; } = "";
}
