using Metaspatial.Domain.Common;
using Metaspatial.Domain.Inventory;
using Metaspatial.Domain.Logistics;
using Metaspatial.Domain.Simulation;
using Metaspatial.Domain.Tenancy;

namespace Metaspatial.Tests.Domain;

public class SimulationRulesTests
{
    private static readonly DateTimeOffset Midnight = new(2026, 10, 5, 0, 0, 0, TimeSpan.FromHours(5.5)); // IST, a Monday

    [Fact]
    public void Demand_is_independent_of_step_size()
    {
        var key = Guid.Parse("01a25669-0000-7000-8000-000000000001");
        var day = DemandModel.UnitsBetween(key, 37.5m, Midnight, Midnight.AddDays(3));
        var stepped = Enumerable.Range(0, 3 * 24 * 4)
            .Sum(i => DemandModel.UnitsBetween(key, 37.5m, Midnight.AddMinutes(15 * i), Midnight.AddMinutes(15 * (i + 1))));
        Assert.Equal(day, stepped);
        Assert.InRange(day, (int)(37.5 * 3 * 0.7), (int)(37.5 * 3 * 1.3) + 3);
    }

    [Fact]
    public void Demand_follows_trading_hours()
    {
        var key = Guid.NewGuid();
        Assert.Equal(0, DemandModel.UnitsBetween(key, 100, Midnight, Midnight.AddHours(9)));          // before stores open
        Assert.Equal(0, DemandModel.UnitsBetween(key, 100, Midnight.AddHours(21), Midnight.AddHours(24))); // after close
        Assert.True(DemandModel.UnitsBetween(key, 100, Midnight.AddHours(9), Midnight.AddHours(21)) > 0);
    }

    [Fact]
    public void Unmet_demand_is_recorded_as_lost_sales()
    {
        var b = new InventoryBalance(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), onHand: 10, safetyStock: 5, reorderPoint: 8, averageDailyDemand: 4);
        Assert.Equal(10, b.ConsumeDemand(14));
        Assert.Equal(0, b.OnHand);
        Assert.Equal(4, b.LostDemandUnits);
        Assert.Equal(StockStatus.Stockout, b.Status);
    }

    [Fact]
    public void Dispatch_short_ships_what_the_origin_cannot_cover_and_keeps_transit_time()
    {
        var planned = new DateTimeOffset(2026, 10, 1, 6, 0, 0, TimeSpan.Zero);
        var s = new Shipment(Guid.NewGuid(), "SHP-T", Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), planned, planned.AddHours(6));
        var full = Guid.NewGuid();
        var partial = Guid.NewGuid();
        var none = Guid.NewGuid();
        s.AddLine(full, 10);
        s.AddLine(partial, 10);
        s.AddLine(none, 10);
        var stock = new Dictionary<Guid, int> { [full] = 50, [partial] = 4, [none] = 0 };

        var shortfall = s.Dispatch(planned.AddHours(1), (p, q) => Math.Min(q, stock[p]));

        Assert.Equal(16, shortfall);
        Assert.Equal(ShipmentStatus.InTransit, s.Status);
        Assert.Equal([(full, 10), (partial, 4)], s.Lines.Select(l => (l.ProductId, l.Quantity)));
        Assert.Equal(planned.AddHours(7), s.Eta);
    }

    [Fact]
    public void Dispatch_with_nothing_to_carry_cancels_the_shipment()
    {
        var planned = DateTimeOffset.UtcNow;
        var s = new Shipment(Guid.NewGuid(), "SHP-T", Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), planned, planned.AddHours(6));
        s.AddLine(Guid.NewGuid(), 5);
        s.Dispatch(planned, (_, _) => 0);
        Assert.Equal(ShipmentStatus.Cancelled, s.Status);
        Assert.Throws<DomainException>(() => s.MarkDelivered(planned));
    }

    [Fact]
    public void Clock_only_moves_forward_and_speeds_are_whitelisted()
    {
        var ws = new Workspace(Guid.NewGuid(), "W", "w", Midnight, mode: WorkspaceMode.Simulated);
        Assert.Throws<DomainException>(() => ws.AdvanceClock(Midnight.AddMinutes(-1)));
        Assert.Throws<DomainException>(() => ws.StartSimulation(123));
        ws.StartSimulation(3600);
        Assert.True(ws.SimulationRunning);
        ws.AdvanceClock(Midnight.AddHours(5));
        ws.ResetClock(Midnight);
        Assert.False(ws.SimulationRunning);
        Assert.Equal(Midnight, ws.SimulationTime);
    }
}
