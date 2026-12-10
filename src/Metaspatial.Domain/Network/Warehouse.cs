using Metaspatial.Domain.Common;
using Metaspatial.Domain.Inventory;

namespace Metaspatial.Domain.Network;

public enum WarehouseKind { Hub, Regional }
public enum ZoneKind { Storage, Inbound, Outbound, Staging }

public sealed class Warehouse : Entity, IWorkspaceScoped
{
    private Warehouse() { }

    public Warehouse(Guid workspaceId, string code, string name, string city, WarehouseKind kind,
        double latitude, double longitude, decimal capacityM3, int dockCount)
    {
        WorkspaceId = workspaceId;
        Code = Guard.Code(code, "Site code", MaxCodeLength);
        Update(name, city, kind, latitude, longitude, capacityM3, dockCount);
    }

    public const int MaxCodeLength = 16;

    public void Update(string name, string city, WarehouseKind kind, double latitude, double longitude, decimal capacityM3, int dockCount)
    {
        if (capacityM3 <= 0) throw new DomainException("Warehouse capacity must be positive.");
        if (dockCount <= 0) throw new DomainException("A warehouse needs at least one dock.");
        if (dockCount > 500) throw new DomainException("A site can have at most 500 docks.");
        Name = Guard.Text(name, "Site name", 160);
        City = Guard.Text(city, "City", 80);
        Kind = kind;
        (Latitude, Longitude) = Guard.Coordinates(latitude, longitude);
        CapacityM3 = Guard.Positive(capacityM3, "Capacity (m³)", 10_000_000m);
        DockCount = dockCount;
    }

    public Guid WorkspaceId { get; private set; }
    public string Code { get; private set; } = "";
    public string Name { get; private set; } = "";
    public string City { get; private set; } = "";
    public WarehouseKind Kind { get; private set; }
    public double Latitude { get; private set; }
    public double Longitude { get; private set; }
    public decimal CapacityM3 { get; private set; }
    public int DockCount { get; private set; }
    public List<WarehouseZone> Zones { get; private set; } = [];

    public WarehouseZone AddZone(string code, string name, ZoneKind kind, decimal capacityM3, string? category = null)
    {
        code = Guard.Code(code, "Zone code", 16);
        if (Zones.Any(z => z.Code == code)) throw new DomainException($"Zone {code} already exists.");
        var zone = new WarehouseZone(Id, code, name, kind, capacityM3, category);
        Zones.Add(zone);
        return zone;
    }

    public void RemoveZone(Guid zoneId)
    {
        var zone = Zones.FirstOrDefault(z => z.Id == zoneId) ?? throw new DomainException("That zone is not part of this site.");
        Zones.Remove(zone);
    }
}

public sealed class WarehouseZone : Entity
{
    private WarehouseZone() { }

    internal WarehouseZone(Guid warehouseId, string code, string name, ZoneKind kind, decimal capacityM3, string? category)
    {
        WarehouseId = warehouseId;
        Code = code;
        Update(name, kind, capacityM3, category);
    }

    public void SetCategory(string? category) => Category = Guard.OptionalText(category, "Category", Inventory.Category.MaxNameLength);

    public void Update(string name, ZoneKind kind, decimal capacityM3, string? category)
    {
        Name = Guard.Text(name, "Zone name", 120);
        Kind = kind;
        CapacityM3 = Guard.Positive(capacityM3, "Zone capacity (m³)", 10_000_000m);
        Category = Guard.OptionalText(category, "Category", Inventory.Category.MaxNameLength);
    }

    public Guid WarehouseId { get; private set; }
    public string Code { get; private set; } = "";
    public string Name { get; private set; } = "";
    public ZoneKind Kind { get; private set; }
    public decimal CapacityM3 { get; private set; }

    /// <summary>Storage zones are slotted by product category.</summary>
    public string? Category { get; private set; }
}

/// <summary>A road lane between two warehouses. Lanes are bidirectional.</summary>
public sealed class TransportLane : Entity, IWorkspaceScoped
{
    private TransportLane() { }

    public TransportLane(Guid workspaceId, Guid originWarehouseId, Guid destinationWarehouseId, string corridor,
        decimal distanceKm, decimal transitHours, decimal tollPerTrip)
    {
        if (originWarehouseId == destinationWarehouseId) throw new DomainException("A lane must connect two different warehouses.");
        WorkspaceId = workspaceId;
        OriginWarehouseId = originWarehouseId;
        DestinationWarehouseId = destinationWarehouseId;
        Update(corridor, distanceKm, transitHours, tollPerTrip);
    }

    public void Update(string corridor, decimal distanceKm, decimal transitHours, decimal tollPerTrip)
    {
        if (distanceKm <= 0 || transitHours <= 0) throw new DomainException("Distance and transit time must be positive.");
        Corridor = Guard.Text(corridor, "Route name", 80);
        DistanceKm = Guard.Positive(distanceKm, "Distance (km)", 20_000m);
        TransitHours = Guard.Positive(transitHours, "Transit time (hours)", 1_000m);
        TollPerTrip = Guard.NonNegative(tollPerTrip, "Toll per trip", 10_000_000m);
    }

    public Guid WorkspaceId { get; private set; }
    public Guid OriginWarehouseId { get; private set; }
    public Guid DestinationWarehouseId { get; private set; }
    public string Corridor { get; private set; } = "";
    public decimal DistanceKm { get; private set; }
    public decimal TransitHours { get; private set; }
    public decimal TollPerTrip { get; private set; }
    public bool IsDisrupted { get; private set; }

    public bool Connects(Guid a, Guid b) =>
        (OriginWarehouseId == a && DestinationWarehouseId == b) || (OriginWarehouseId == b && DestinationWarehouseId == a);

    /// <summary>Trip cost for a vehicle travelling this lane.</summary>
    public decimal TripCost(decimal vehicleCostPerKm) => Math.Round(DistanceKm * vehicleCostPerKm + TollPerTrip, 2);
}
