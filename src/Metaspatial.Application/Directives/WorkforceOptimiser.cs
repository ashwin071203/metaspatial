using System.Text.Json;
using Metaspatial.Application.Intelligence;
using Metaspatial.Contracts.Directives;
using Metaspatial.Domain.Network;

namespace Metaspatial.Application.Directives;

/// <summary>
/// The workforce's optimisation tool. Given the run's network snapshot and the directive's scope, it asks the OR-Tools solver for
/// the cheapest transfer plan (transport cost + margin lost to shortages) and adds it as one more option. The finance agent then
/// costs it through the same projection as the heuristic options, so the supervisor compares like with like. The solver is
/// optional: when it is unavailable the step says so and the directive continues with the heuristic options.
/// </summary>
public sealed class WorkforceOptimiser(IMlService ml)
{
    public const string OptionKey = "optimised";
    public const int TimeLimitSeconds = 8;

    public async Task<AgentResult> RunAsync(WorkforceRun run, CancellationToken ct)
    {
        run.Options.RemoveAll(o => o.Key == OptionKey);
        if (!ml.Enabled) return Unavailable("No optimiser is configured.");

        var net = run.Network;
        var scopeProducts = run.Scope.Select(b => b.ProductId).ToHashSet();
        var rebalance = run.Requirements.Intent == "rebalance";
        var used = net.Balances.GroupBy(b => b.WarehouseId)
            .ToDictionary(g => g.Key, g => g.Sum(b => b.OnHand * (net.Products.TryGetValue(b.ProductId, out var p) ? p.UnitVolumeM3 : 0)));
        var inbound = net.OpenShipments.Where(s => SupplyProjection.DayIndex(run.SimulationTime, s.Eta) < run.Horizon)
            .SelectMany(s => s.Lines.Select(l => (s.DestinationWarehouseId, l.ProductId, l.Quantity)))
            .GroupBy(x => (x.DestinationWarehouseId, x.ProductId)).ToDictionary(g => g.Key, g => g.Sum(x => x.Quantity));

        var positions = new List<object>();
        foreach (var b in net.Balances.Where(b => scopeProducts.Contains(b.ProductId) && net.Products[b.ProductId].UnitVolumeM3 > 0))
        {
            var site = net.Warehouses[b.WarehouseId];
            var demand = Enumerable.Range(0, run.Horizon).Sum(d => SupplyProjection.DailyDemand(b, run.SimulationTime, d, run.ScopeIds.Contains(b.Id) ? run.Surge : 0));
            var arriving = inbound.GetValueOrDefault((b.WarehouseId, b.ProductId));
            // The same rules as the logistics agent: the hub keeps its reorder point (and gives nothing when rebalancing); only positions
            // in the directive's scope may receive. Out-of-scope positions are described so they neither need nor give beyond their surplus.
            decimal keep = site.Kind == WarehouseKind.Hub ? (rebalance ? b.Available + arriving : b.ReorderPoint) : b.SafetyStock;
            if (!run.ScopeIds.Contains(b.Id) && keep + demand > b.Available + arriving) { keep = Math.Max(0, b.Available + arriving - demand); }
            positions.Add(new
            {
                site_id = Id(b.WarehouseId), product_id = Id(b.ProductId), available = b.Available, inbound = arriving,
                safety_stock = (double)keep, forecast_units = (double)Math.Max(0, demand),
            });
        }
        var request = new
        {
            horizon_days = Math.Clamp(run.Horizon, 1, 90),
            sites = net.Warehouses.Values.Select(w => new { id = Id(w.Id), code = w.Code, capacity_m3 = w.CapacityM3 > 0 ? (double?)w.CapacityM3 : null,
                used_m3 = (double)used.GetValueOrDefault(w.Id) }),
            products = net.Products.Values.Where(p => scopeProducts.Contains(p.Id) && p.UnitVolumeM3 > 0).Select(p => new
            {
                id = Id(p.Id), sku = p.Sku, unit_volume_m3 = (double)p.UnitVolumeM3, unit_margin = (double)Math.Max(0, p.UnitPrice - p.UnitCost), unit_cost = (double)p.UnitCost,
            }),
            positions,
            lanes = net.Lanes.SelectMany(l => new[]
            {
                new { id = Id(l.Id), from = Id(l.OriginWarehouseId), to = Id(l.DestinationWarehouseId), distance_km = (double)l.DistanceKm, transit_hours = (double)l.TransitHours, toll = (double)l.TollPerTrip, closed = l.IsDisrupted },
                new { id = Id(l.Id) + "-r", from = Id(l.DestinationWarehouseId), to = Id(l.OriginWarehouseId), distance_km = (double)l.DistanceKm, transit_hours = (double)l.TransitHours, toll = (double)l.TollPerTrip, closed = l.IsDisrupted },
            }),
            vehicles = net.Warehouses.Keys.SelectMany(w => net.FreeVehiclesAt(w)).Select(v => new
            {
                id = Id(v.Id), site_id = Id(v.CurrentWarehouseId!.Value), capacity_m3 = (double)v.CapacityM3, cost_per_km = (double)v.CostPerKm,
            }),
            require_full_coverage = false, include_alternatives = false, time_limit_seconds = (double)TimeLimitSeconds, seed = 0,
        };
        if (positions.Count == 0) return Unavailable("No product in scope has a unit volume, so transfers cannot be sized.");

        JsonElement result;
        try { result = await ml.OptimiseAsync("transfers", request, ct); }
        catch (Exception ex) when (ex is MlUnavailableException or MlRejectedException)
        {
            return Unavailable(ex.Message);
        }

        var status = result.TryGetProperty("status", out var st) ? st.GetString() ?? "UNKNOWN" : "UNKNOWN";
        var proven = result.TryGetProperty("proven_optimal", out var po) && po.ValueKind == JsonValueKind.True;
        var gap = result.TryGetProperty("gap", out var g) && g.ValueKind == JsonValueKind.Number ? g.GetDouble() : (double?)null;
        if (status is not ("OPTIMAL" or "FEASIBLE"))
            return new AgentResult($"The solver found no transfer plan (status {status}); the plan uses the heuristic options.",
                new { Status = status, Option = (string?)null });

        var option = new OptionDraft
        {
            Key = OptionKey, Title = "Optimised transfers (OR-Tools)",
            Description = "Transfers chosen by the CP-SAT solver to minimise transport cost plus the margin lost to shortages, over every free truck and lane.",
        };
        option.Caveats.Add(proven ? "Proven optimal for the solver's model (one trip per truck, need = safety stock + demand over the horizon)."
            : $"Best found within {TimeLimitSeconds} s, not proven optimal (gap {gap ?? 0:P1}).");
        var departure = run.SimulationTime + (run.Requirements.Urgent ? TimeSpan.FromMinutes(30) : TimeSpan.FromHours(1));
        foreach (var m in result.TryGetProperty("moves", out var moves) ? moves.EnumerateArray() : Enumerable.Empty<JsonElement>())
        {
            var laneId = G(m.GetProperty("lane_id").GetString());
            var from = G(m.GetProperty("from").GetString());
            var to = G(m.GetProperty("to").GetString());
            var lane = net.Lanes.FirstOrDefault(l => l.Id == laneId);
            if (lane is null || !net.Warehouses.ContainsKey(from) || !net.Warehouses.ContainsKey(to)) continue;
            var trucks = m.GetProperty("vehicle_ids").EnumerateArray().Select(v => G(v.GetString())).ToList();
            var eta = departure.AddHours((double)lane.TransitHours);
            var day = SupplyProjection.DayIndex(run.SimulationTime, eta);
            var departureDay = SupplyProjection.DayIndex(run.SimulationTime, departure);
            var backDay = SupplyProjection.DayIndex(run.SimulationTime, departure.AddHours((double)lane.TransitHours * 2));
            foreach (var t in trucks) option.Changes.VehicleFreeFrom[t] = backDay;
            var lines = new List<MoveLineDto>();
            decimal value = 0, volume = 0;
            foreach (var l in m.GetProperty("lines").EnumerateArray())
            {
                var pid = G(l.GetProperty("product_id").GetString());
                var units = l.GetProperty("units").GetInt32();
                if (!net.Products.TryGetValue(pid, out var p) || units <= 0) continue;
                lines.Add(new MoveLineDto(p.Id, p.Sku, units));
                value += units * p.UnitCost;
                volume += units * p.UnitVolumeM3;
                if (net.Position(to, pid) is { } dst) option.Changes.Add(dst.Id, day, units);
                if (net.Position(from, pid) is { } src) option.Changes.Add(src.Id, departureDay, -units);
            }
            if (lines.Count == 0) continue;
            var cost = trucks.Sum(t => net.Vehicles.FirstOrDefault(v => v.Id == t) is { } v ? lane.TripCost(v.CostPerKm) : 0);
            option.Moves.Add(new PlannedMoveDto(from, run.CodeOf(from), to, run.CodeOf(to), lane.Id, trucks.Count, lines.Sum(x => x.Units), Math.Round(value, 0),
                Math.Round(volume, 2), departure, eta, Math.Round(cost, 0), lines));
        }
        if (option.Moves.Count == 0)
            return new AgentResult($"The solver ({status}{(proven ? ", proven optimal" : "")}) finds that no transfer pays for itself; nothing to add.",
                new { Status = status, Proven = proven, Option = (string?)null });

        run.Options.Add(option);
        return new AgentResult(
            $"Solver plan ({(proven ? "proven optimal" : $"not proven optimal, gap {gap ?? 0:P1}")}): {option.Moves.Count} lane(s), {option.Moves.Sum(x => x.Trucks)} truck(s), " +
            $"{option.Moves.Sum(x => x.Units):N0} units. Costed by the finance agent alongside the other options.",
            new { Status = status, Proven = proven, Gap = gap, Option = option.Key, option.Moves, Explanation = result.TryGetProperty("explanation", out var e) ? e.GetString() : null });
    }

    private static AgentResult Unavailable(string reason) =>
        new($"Optimiser not used: {reason} The plan uses the heuristic options.", new { Status = "UNAVAILABLE", Reason = reason, Option = (string?)null });

    private static string Id(Guid g) => g.ToString("N");
    private static Guid G(string? s) => Guid.TryParseExact(s is { Length: > 32 } ? s[..32] : s, "N", out var g) ? g : Guid.Empty;
}
