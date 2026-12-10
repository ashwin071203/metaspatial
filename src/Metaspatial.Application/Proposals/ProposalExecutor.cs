using Metaspatial.Application.Abstractions;
using Metaspatial.Contracts.Directives;
using Metaspatial.Contracts.Proposals;
using Metaspatial.Domain.Logistics;
using Metaspatial.Domain.Procurement;
using Metaspatial.Domain.Proposals;
using Metaspatial.Domain.Simulation;
using Metaspatial.Domain.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace Metaspatial.Application.Proposals;

/// <summary>A plan option that cannot be applied to the network as it is now. Nothing has been changed.</summary>
public sealed class ExecutionBlockedException(string message) : Exception(message);

/// <summary>
/// Applies an approved option to the live network: transfers become planned shipments on free trucks, purchases
/// become supplier orders. The plan is re-validated first against current stock and fleet, because the simulation
/// may have moved on since it was computed; if anything no longer holds, nothing is created. Timings keep the plan's
/// lead times, measured from the current simulation time. Callers must hold the workspace's simulation lock.
/// </summary>
public sealed class ProposalExecutor(IAppDbContext db, TimeProvider time)
{
    public async Task<(ProposalExecutionDto Result, SimulationEvent Event)> ExecuteAsync(Workspace ws, Proposal proposal, PlanOptionDto option,
        CancellationToken ct)
    {
        // Real time in a live workspace: what it creates are real planned shipments and open orders that people then depart and receive.
        var now = ws.Now(time.GetUtcNow());
        var warehouses = await db.Warehouses.AsNoTracking().ToDictionaryAsync(w => w.Id, ct);
        var products = await db.Products.AsNoTracking().ToDictionaryAsync(p => p.Id, ct);
        var lanes = await db.TransportLanes.AsNoTracking().ToDictionaryAsync(l => l.Id, ct);
        var balances = await db.InventoryBalances.AsNoTracking().ToDictionaryAsync(b => (b.WarehouseId, b.ProductId), ct);
        var vehicles = await db.Vehicles.AsNoTracking().ToListAsync(ct);
        ShipmentStatus[] queued = [ShipmentStatus.Planned, ShipmentStatus.Loading];
        var queuedShipments = await db.Shipments.AsNoTracking().Include(s => s.Lines).Where(s => queued.Contains(s.Status)).ToListAsync(ct);
        var promised = queuedShipments.Select(s => s.VehicleId).ToHashSet();
        string Code(Guid id) => warehouses.TryGetValue(id, out var w) ? w.Code : "?";

        // 1 · Stock: each source must still hold what the plan takes from it, after anything already queued to leave.
        var needs = option.Moves.SelectMany(m => m.Lines.Select(l => (m.FromWarehouseId, l.ProductId, l.Units, l.Sku)))
            .GroupBy(x => (x.FromWarehouseId, x.ProductId));
        foreach (var n in needs)
        {
            var wanted = n.Sum(x => x.Units);
            var committed = queuedShipments.Where(s => s.OriginWarehouseId == n.Key.FromWarehouseId)
                .SelectMany(s => s.Lines).Where(l => l.ProductId == n.Key.ProductId).Sum(l => l.Quantity);
            var available = balances.TryGetValue(n.Key, out var b) ? b.Available - committed : 0;
            if (available < wanted)
                throw new ExecutionBlockedException($"{Code(n.Key.FromWarehouseId)} now has {Math.Max(0, available):N0} of {n.First().Sku} free to send; " +
                    $"the plan needs {wanted:N0}. Run the directive again for a plan based on current stock.");
        }

        // 2 · Trucks: load each move onto free trucks at its source, largest first.
        var numbers = (await db.Shipments.Select(s => s.Number).ToListAsync(ct)).ToHashSet();
        var serial = 1000 + numbers.Count;
        string NextShipment()
        {
            string n;
            do n = $"SHP-{now.ToOffset(DemandModel.Ist):yy}-{++serial}"; while (!numbers.Add(n));
            return n;
        }

        var used = new HashSet<Guid>();
        var created = new List<(Shipment Shipment, Vehicle Vehicle)>();
        foreach (var move in option.Moves)
        {
            if (!lanes.TryGetValue(move.LaneId, out var lane))
                throw new ExecutionBlockedException($"The {move.FromCode} → {move.ToCode} lane no longer exists.");
            var free = vehicles.Where(v => v.Status == VehicleStatus.Available && v.CurrentWarehouseId == move.FromWarehouseId
                                           && !promised.Contains(v.Id) && !used.Contains(v.Id))
                .OrderByDescending(v => v.CapacityM3).ThenBy(v => v.Registration).ToList();
            var lead = move.Departure - proposal.PlannedAt;
            var departure = now + (lead < TimeSpan.FromMinutes(30) ? TimeSpan.FromMinutes(30) : lead);
            var eta = departure.AddHours((double)lane.TransitHours);

            var queue = new Queue<(Guid ProductId, int Units)>(move.Lines.Select(l => (l.ProductId, l.Units)));
            while (queue.Count > 0)
            {
                var truck = free.FirstOrDefault(v => !used.Contains(v.Id))
                            ?? throw new ExecutionBlockedException($"Not enough free trucks at {move.FromCode} for {move.FromCode} → {move.ToCode}. " +
                                                                   "Run the directive again for a plan based on the current fleet.");
                used.Add(truck.Id);
                var shipment = new Shipment(ws.Id, NextShipment(), move.FromWarehouseId, move.ToWarehouseId, lane.Id, truck.Id, departure, eta);
                var capacity = truck.CapacityM3;
                while (queue.Count > 0)
                {
                    var (productId, units) = queue.Peek();
                    var vol = products.TryGetValue(productId, out var p) && p.UnitVolumeM3 > 0 ? p.UnitVolumeM3 : 0.001m;
                    var fit = (int)Math.Min(units, Math.Floor(capacity / vol));
                    if (fit <= 0) break;
                    shipment.AddLine(productId, fit);
                    capacity -= fit * vol;
                    queue.Dequeue();
                    if (fit < units) { queue = new Queue<(Guid, int)>(new[] { (productId, units - fit) }.Concat(queue)); break; }
                }
                if (shipment.Lines.Count == 0) throw new ExecutionBlockedException($"A product on {move.FromCode} → {move.ToCode} is larger than any free truck.");
                created.Add((shipment, truck));
            }
        }

        // 3 · Supplier orders for the purchases, keeping the plan's lead time.
        var orderNumbers = (await db.SupplierOrders.Select(o => o.Number).ToListAsync(ct)).ToHashSet();
        var orderSerial = orderNumbers.Count;
        var orders = new List<SupplierOrder>();
        var chosenSuppliers = option.Purchases.Where(p => p.SupplierId is not null).Select(p => p.SupplierId!.Value).Distinct().ToList();
        var suppliers = chosenSuppliers.Count == 0 ? new HashSet<Guid>()
            : (await db.Suppliers.AsNoTracking().Where(s => chosenSuppliers.Contains(s.Id)).Select(s => s.Id).ToListAsync(ct)).ToHashSet();
        foreach (var p in option.Purchases)
        {
            if (!warehouses.ContainsKey(p.WarehouseId) || !products.ContainsKey(p.ProductId))
                throw new ExecutionBlockedException($"{p.Sku} at {p.WarehouseCode} no longer exists in this workspace.");
            if (p.SupplierId is { } sid && !suppliers.Contains(sid))
                throw new ExecutionBlockedException($"Supplier {p.SupplierCode} chosen for {p.Sku} no longer exists in this workspace. Run the optimisation again.");
            var lead = p.ExpectedArrival - proposal.PlannedAt;
            string number;
            do number = $"PO-{now.ToOffset(DemandModel.Ist):yy}-{++orderSerial:0000}"; while (!orderNumbers.Add(number));
            orders.Add(new SupplierOrder(ws.Id, number, p.WarehouseId, p.ProductId, p.Units, p.Cost, now,
                now + (lead < TimeSpan.FromHours(1) ? TimeSpan.FromHours(1) : lead), proposal.Id, p.SupplierId));
        }

        if (created.Count == 0 && orders.Count == 0) throw new ExecutionBlockedException("The option has nothing to execute.");

        db.Shipments.AddRange(created.Select(c => c.Shipment));
        db.SupplierOrders.AddRange(orders);

        var result = new ProposalExecutionDto(
            created.Select(c => new ExecutedShipmentDto(c.Shipment.Id, c.Shipment.Number, Code(c.Shipment.OriginWarehouseId), Code(c.Shipment.DestinationWarehouseId),
                c.Vehicle.Registration, c.Shipment.Lines.Sum(l => l.Quantity), c.Shipment.PlannedDeparture, c.Shipment.Eta)).ToList(),
            orders.Select(o => new ExecutedOrderDto(o.Id, o.Number, Code(o.WarehouseId), products[o.ProductId].Sku, o.Units, o.TotalCost, o.ExpectedArrival)).ToList());

        var parts = new List<string>();
        if (result.Shipments.Count > 0) parts.Add($"{result.Shipments.Count} shipment{(result.Shipments.Count == 1 ? "" : "s")} planned");
        if (result.Orders.Count > 0) parts.Add($"{result.Orders.Count} supplier order{(result.Orders.Count == 1 ? "" : "s")} placed");
        var e = new SimulationEvent(ws.Id, now, SimulationEventKind.ProposalExecuted, EventSeverity.Info, $"{proposal.Number} executed: {string.Join(", ", parts)}",
            $"{proposal.Title} from {proposal.DirectiveNumber}. " + string.Join(" ", result.Shipments.Select(s => $"{s.Number} {s.FromCode} → {s.ToCode} departs {s.PlannedDeparture.ToOffset(DemandModel.Ist):dd MMM HH:mm} IST."))
            + (ws.IsLive ? " Record departures in Logistics and deliveries in Procurement as they happen." : ""),
            created.FirstOrDefault().Shipment?.DestinationWarehouseId ?? orders.FirstOrDefault()?.WarehouseId);
        db.SimulationEvents.Add(e);
        return (result, e);
    }
}
