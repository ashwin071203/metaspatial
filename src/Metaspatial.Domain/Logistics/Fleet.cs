using Metaspatial.Domain.Common;

namespace Metaspatial.Domain.Logistics;

public enum VehicleType { Lcv14Ft, Truck20Ft, Truck32Ft, Other }
public enum VehicleStatus { Available, Loading, InTransit, Maintenance }

public sealed class Vehicle : Entity, IWorkspaceScoped
{
    private Vehicle() { }

    public Vehicle(Guid workspaceId, string registration, VehicleType type, decimal capacityM3, decimal capacityKg,
        decimal costPerKm, Guid homeWarehouseId)
    {
        WorkspaceId = workspaceId;
        Registration = Guard.Text(registration, "Registration", 20).ToUpperInvariant();
        Update(type, capacityM3, capacityKg, costPerKm, homeWarehouseId);
        CurrentWarehouseId = homeWarehouseId;
        Status = VehicleStatus.Available;
    }

    /// <summary>Changes the vehicle's specification or home site. A truck standing at its old home moves its location with it.</summary>
    public void Update(VehicleType type, decimal capacityM3, decimal capacityKg, decimal costPerKm, Guid homeWarehouseId)
    {
        if (!Enum.IsDefined(type)) throw new DomainException("Unknown vehicle type.");
        Type = type;
        CapacityM3 = Guard.Positive(capacityM3, "Capacity (m³)", 500m);
        CapacityKg = Guard.Positive(capacityKg, "Payload (kg)", 100_000m);
        CostPerKm = Guard.Positive(costPerKm, "Cost per km", 100_000m);
        if (HomeWarehouseId != homeWarehouseId && HomeWarehouseId != Guid.Empty && Status == VehicleStatus.Available && CurrentWarehouseId == HomeWarehouseId)
            CurrentWarehouseId = homeWarehouseId;
        HomeWarehouseId = homeWarehouseId;
    }

    public Guid WorkspaceId { get; private set; }
    public string Registration { get; private set; } = "";
    public VehicleType Type { get; private set; }
    public decimal CapacityM3 { get; private set; }
    public decimal CapacityKg { get; private set; }
    public decimal CostPerKm { get; private set; }
    public Guid HomeWarehouseId { get; private set; }
    public Guid? CurrentWarehouseId { get; private set; }
    public VehicleStatus Status { get; private set; }

    public void Depart()
    {
        if (Status is not (VehicleStatus.Available or VehicleStatus.Loading))
            throw new DomainException($"Vehicle {Registration} cannot depart while {Status}.");
        Status = VehicleStatus.InTransit;
        CurrentWarehouseId = null;
    }

    /// <summary>When an empty vehicle driving back to its home site gets there (null unless returning).</summary>
    public DateTimeOffset? ReturnsAt { get; private set; }

    /// <summary>After delivering away from home, the vehicle drives back empty and is unavailable until it arrives.</summary>
    public void BeginReturn(DateTimeOffset returnsAt)
    {
        if (Status != VehicleStatus.Available) throw new DomainException($"Vehicle {Registration} cannot start a return trip while {Status}.");
        Status = VehicleStatus.InTransit;
        CurrentWarehouseId = null;
        ReturnsAt = returnsAt;
    }

    public void Restore(VehicleStatus status, Guid? currentWarehouseId, DateTimeOffset? returnsAt)
    {
        Status = status;
        CurrentWarehouseId = currentWarehouseId;
        ReturnsAt = returnsAt;
    }

    /// <summary>An independent copy with the same identity, for detached simulation branches.</summary>
    public Vehicle Detach() => new(WorkspaceId, Registration, Type, CapacityM3, CapacityKg, CostPerKm, HomeWarehouseId)
    {
        Id = Id, Status = Status, CurrentWarehouseId = CurrentWarehouseId, ReturnsAt = ReturnsAt,
    };

    public void Arrive(Guid warehouseId)
    {
        Status = VehicleStatus.Available;
        CurrentWarehouseId = warehouseId;
        ReturnsAt = null;
    }
}

public enum ShipmentStatus { Planned, Loading, InTransit, Delayed, Delivered, Cancelled }

public sealed class Shipment : Entity, IWorkspaceScoped
{
    private Shipment() { }

    public Shipment(Guid workspaceId, string number, Guid originWarehouseId, Guid destinationWarehouseId, Guid laneId,
        Guid vehicleId, DateTimeOffset plannedDeparture, DateTimeOffset eta)
    {
        if (eta <= plannedDeparture) throw new DomainException("ETA must be after departure.");
        WorkspaceId = workspaceId;
        Number = number;
        OriginWarehouseId = originWarehouseId;
        DestinationWarehouseId = destinationWarehouseId;
        LaneId = laneId;
        VehicleId = vehicleId;
        PlannedDeparture = plannedDeparture;
        Eta = eta;
        Status = ShipmentStatus.Planned;
    }

    public Guid WorkspaceId { get; private set; }
    public string Number { get; private set; } = "";
    public Guid OriginWarehouseId { get; private set; }
    public Guid DestinationWarehouseId { get; private set; }
    public Guid LaneId { get; private set; }
    public Guid VehicleId { get; private set; }
    public ShipmentStatus Status { get; private set; }
    public DateTimeOffset PlannedDeparture { get; private set; }
    public DateTimeOffset? DepartedAt { get; private set; }
    public DateTimeOffset Eta { get; private set; }
    public DateTimeOffset? DeliveredAt { get; private set; }
    public List<ShipmentLine> Lines { get; private set; } = [];

    public void AddLine(Guid productId, int quantity)
    {
        if (quantity <= 0) throw new DomainException("Shipment quantity must be positive.");
        if (Status != ShipmentStatus.Planned) throw new DomainException("Lines can only be added to planned shipments.");
        Lines.Add(new ShipmentLine(Id, productId, quantity));
    }

    public void MarkDeparted(DateTimeOffset at)
    {
        if (Status is not (ShipmentStatus.Planned or ShipmentStatus.Loading))
            throw new DomainException($"Shipment {Number} cannot depart from status {Status}.");
        Status = ShipmentStatus.InTransit;
        DepartedAt = at;
    }

    /// <summary>
    /// Departs a planned shipment, issuing each line from origin stock through <paramref name="issue"/>.
    /// Lines the origin cannot fully cover are short-shipped; a shipment with nothing to carry is cancelled.
    /// Returns the units that could not be shipped.
    /// </summary>
    public int Dispatch(DateTimeOffset at, Func<Guid, int, int> issue)
    {
        if (Status is not (ShipmentStatus.Planned or ShipmentStatus.Loading))
            throw new DomainException($"Shipment {Number} cannot depart from status {Status}.");
        var shortfall = 0;
        foreach (var line in Lines.ToList())
        {
            var issued = issue(line.ProductId, line.Quantity);
            shortfall += line.Quantity - issued;
            if (issued == 0) Lines.Remove(line);
            else line.SetQuantity(issued);
        }
        if (Lines.Count == 0)
        {
            Status = ShipmentStatus.Cancelled;
            return shortfall;
        }
        // Keep the planned transit time when departing late.
        Eta = at + (Eta - PlannedDeparture);
        Status = ShipmentStatus.InTransit;
        DepartedAt = at;
        return shortfall;
    }

    public void MarkDelivered(DateTimeOffset at)
    {
        if (Status is not (ShipmentStatus.InTransit or ShipmentStatus.Delayed))
            throw new DomainException($"Shipment {Number} cannot be delivered from status {Status}.");
        Status = ShipmentStatus.Delivered;
        DeliveredAt = at;
    }

    public void Restore(ShipmentStatus status, DateTimeOffset? departedAt, DateTimeOffset eta, DateTimeOffset? deliveredAt,
        IReadOnlyList<(Guid ProductId, int Quantity)> lines)
    {
        Status = status;
        DepartedAt = departedAt;
        Eta = eta;
        DeliveredAt = deliveredAt;
        foreach (var (productId, qty) in lines)
        {
            var line = Lines.FirstOrDefault(l => l.ProductId == productId);
            if (line is null) Lines.Add(new ShipmentLine(Id, productId, qty));
            else line.SetQuantity(qty);
        }
        Lines.RemoveAll(l => lines.All(x => x.ProductId != l.ProductId));
    }

    /// <summary>Recreates a shipment exactly as captured in a checkpoint (same identity and number).</summary>
    public static Shipment FromSnapshot(Guid id, Guid workspaceId, string number, Guid originWarehouseId, Guid destinationWarehouseId, Guid laneId,
        Guid vehicleId, DateTimeOffset plannedDeparture, ShipmentStatus status, DateTimeOffset? departedAt, DateTimeOffset eta, DateTimeOffset? deliveredAt,
        IReadOnlyList<(Guid ProductId, int Quantity)> lines)
    {
        var s = new Shipment(workspaceId, number, originWarehouseId, destinationWarehouseId, laneId, vehicleId, plannedDeparture, plannedDeparture.AddMinutes(1)) { Id = id };
        s.Restore(status, departedAt, eta, deliveredAt, lines);
        return s;
    }

    /// <summary>Called off by a dispatcher before it leaves; nothing has been loaded, so no stock moves.</summary>
    public void Cancel()
    {
        if (Status is not (ShipmentStatus.Planned or ShipmentStatus.Loading))
            throw new DomainException($"{Number} has already left ({Status}); only planned shipments can be cancelled.");
        Status = ShipmentStatus.Cancelled;
    }

    public void MarkDelayed(DateTimeOffset newEta)
    {
        if (Status != ShipmentStatus.InTransit && Status != ShipmentStatus.Delayed)
            throw new DomainException("Only moving shipments can be delayed.");
        Status = ShipmentStatus.Delayed;
        Eta = newEta;
    }

    /// <summary>Fraction (0..1) of the journey completed at the given simulation time.</summary>
    public double ProgressAt(DateTimeOffset simTime)
    {
        if (Status == ShipmentStatus.Delivered) return 1;
        if (DepartedAt is not { } dep) return 0;
        var total = (Eta - dep).TotalMinutes;
        if (total <= 0) return 1;
        return Math.Clamp((simTime - dep).TotalMinutes / total, 0, 1);
    }
}

public sealed class ShipmentLine
{
    private ShipmentLine() { }
    internal ShipmentLine(Guid shipmentId, Guid productId, int quantity) { ShipmentId = shipmentId; ProductId = productId; Quantity = quantity; }
    public Guid ShipmentId { get; private set; }
    public Guid ProductId { get; private set; }
    public int Quantity { get; private set; }
    internal void SetQuantity(int quantity)
    {
        if (quantity <= 0) throw new DomainException("Shipment quantity must be positive.");
        Quantity = quantity;
    }
}
