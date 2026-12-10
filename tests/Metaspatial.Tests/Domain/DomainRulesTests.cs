using Metaspatial.Domain.Access;
using Metaspatial.Domain.Common;
using Metaspatial.Domain.Inventory;
using Metaspatial.Domain.Logistics;
using Metaspatial.Domain.Network;

namespace Metaspatial.Tests.Domain;

public class DomainRulesTests
{
    [Theory]
    [InlineData(0, 10, 20, StockStatus.Stockout)]
    [InlineData(5, 10, 20, StockStatus.Critical)]
    [InlineData(10, 10, 20, StockStatus.Low)]
    [InlineData(20, 10, 20, StockStatus.Low)]
    [InlineData(21, 10, 20, StockStatus.Healthy)]
    public void Stock_status_follows_safety_stock_and_reorder_point(int available, int safety, int reorder, StockStatus expected) =>
        Assert.Equal(expected, InventoryBalance.Classify(available, safety, reorder));

    [Fact]
    public void Days_of_cover_uses_available_stock_and_demand()
    {
        var b = new InventoryBalance(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), onHand: 120, safetyStock: 20, reorderPoint: 40, averageDailyDemand: 8);
        Assert.Equal(15m, b.DaysOfCover);
    }

    [Fact]
    public void Reorder_point_below_safety_stock_is_rejected() =>
        Assert.Throws<DomainException>(() => new InventoryBalance(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 10, 50, 20, 1));

    [Fact]
    public void Shipment_progress_is_proportional_to_elapsed_simulation_time()
    {
        var dep = new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero);
        var s = new Shipment(Guid.NewGuid(), "S-1", Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), dep, dep.AddHours(10));
        Assert.Equal(0, s.ProgressAt(dep.AddHours(5))); // not departed yet
        s.MarkDeparted(dep);
        Assert.Equal(0.5, s.ProgressAt(dep.AddHours(5)), 3);
        Assert.Equal(1, s.ProgressAt(dep.AddHours(20)));
    }

    [Fact]
    public void Delivered_or_planned_shipments_cannot_be_delayed()
    {
        var dep = DateTimeOffset.UtcNow;
        var s = new Shipment(Guid.NewGuid(), "S-2", Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), dep, dep.AddHours(2));
        Assert.Throws<DomainException>(() => s.MarkDelayed(dep.AddHours(5)));
    }

    [Fact]
    public void Lane_trip_cost_is_distance_times_rate_plus_tolls()
    {
        var lane = new TransportLane(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "NH48", 346, 7.5m, 1850);
        Assert.Equal(346 * 54m + 1850, lane.TripCost(54));
    }

    [Fact]
    public void Role_rejects_unknown_permissions()
    {
        var role = new Role(Guid.NewGuid(), "custom", "Custom", "", 0, false);
        Assert.Throws<DomainException>(() => role.SetPermissions(["inventory.read", "root.everything"]));
    }

    [Fact]
    public void Viewer_template_has_no_write_permissions()
    {
        var viewer = SystemRoles.Templates.Single(t => t.Key == SystemRoles.Viewer);
        Assert.DoesNotContain(viewer.Permissions, p => p.EndsWith(".manage") || p.EndsWith(".propose") || p.EndsWith(".decide")
            || p.EndsWith(".submit") || p.EndsWith(".run"));
    }

    [Fact]
    public void Every_template_permission_exists_in_catalog() =>
        Assert.All(SystemRoles.Templates.SelectMany(t => t.Permissions), p => Assert.True(Permissions.Exists(p), p));
}
