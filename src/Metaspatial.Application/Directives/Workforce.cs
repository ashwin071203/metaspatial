using Metaspatial.Contracts.Directives;
using Metaspatial.Domain.Directives;
using Metaspatial.Domain.Inventory;
using Metaspatial.Domain.Network;

namespace Metaspatial.Application.Directives;

/// <summary>A failure the agent cannot fix by retrying (e.g. nothing matches the directive's scope).</summary>
public sealed class AgentRejection(string message) : Exception(message);

/// <summary>Working state shared by the agents of one directive run (in memory; each task's output is also persisted).</summary>
public sealed class WorkforceRun
{
    public required DirectiveRequirements Requirements { get; init; }
    public required DateTimeOffset SimulationTime { get; init; }
    public required NetworkData Network { get; init; }

    public decimal Surge => Requirements.DemandSurgePercent ?? 0;
    public int Horizon => Requirements.HorizonDays;

    public List<InventoryBalance> Scope { get; } = [];
    public HashSet<Guid> ScopeIds { get; } = [];
    public Dictionary<Guid, PositionOutcome> Baseline { get; set; } = [];
    public List<PositionRiskDto> Risks { get; } = [];
    public List<OptionDraft> Options { get; } = [];
    public PlanDto? Plan { get; set; }

    internal Product ProductOf(InventoryBalance b) => Network.Products[b.ProductId];
    internal string CodeOf(Guid warehouseId) => Network.Warehouses[warehouseId].Code;
}

public sealed class OptionDraft
{
    public required string Key { get; init; }
    public required string Title { get; init; }
    public required string Description { get; set; }
    public List<PlannedMoveDto> Moves { get; } = [];
    public List<PlannedPurchaseDto> Purchases { get; } = [];
    public List<string> Caveats { get; } = [];
    /// <summary>Stock and vehicle changes this option makes, fed into the same projection as the baseline.</summary>
    public ProjectionChanges Changes { get; } = new();
    /// <summary>Units still short per position after this option's moves (input to procurement).</summary>
    public Dictionary<Guid, int> Residual { get; } = [];
    public OptionEvaluation? Evaluation { get; set; }
}

public sealed record OptionEvaluation(string Key, decimal TransportCost, decimal PurchaseCost, decimal PurchasePremium, decimal TotalCost,
    int UnitsMoved, int LostUnits, decimal LostMargin, decimal MarginProtected, decimal NetBenefit, bool WithinBudget);

/// <summary>An agent's result: a one-line summary for the timeline and a structured output for the record.</summary>
public sealed record AgentResult(string Summary, object Output);

/// <summary>
/// The six agents. Each is deterministic and works only from the network snapshot and the outputs of the tasks it depends on.
/// </summary>
public static class Workforce
{
    /// <summary>Simulated supplier terms for direct-to-DC spot purchases.</summary>
    public const decimal SpotPremium = 0.08m;
    public static readonly TimeSpan SpotLeadTime = TimeSpan.FromHours(72);
    private static readonly TimeSpan LoadingTime = TimeSpan.FromHours(1);
    private static readonly TimeSpan UrgentLoadingTime = TimeSpan.FromMinutes(30);

    /// <summary>
    /// Supervisor: decomposes the directive into a task graph appropriate to its intent. With an optimiser available, a solver step
    /// adds one more transfer option for the finance agent to cost alongside the heuristic ones.
    /// </summary>
    public static void PlanTasks(Directive d, DirectiveRequirements r, bool optimiser = false)
    {
        d.AddTask("scope", AgentKind.Supervisor, "Resolve scope", []);
        d.AddTask("forecast", AgentKind.Demand, "Forecast demand", ["scope"]);
        d.AddTask("projection", AgentKind.Inventory, "Project stock and find risks", ["forecast"]);
        if (r.Intent == "assess")
        {
            d.AddTask("plan", AgentKind.Supervisor, "Summarise risk", ["projection"]);
            return;
        }
        d.AddTask("logistics", AgentKind.Logistics, "Plan transfers", ["projection"]);
        d.AddTask("procurement", AgentKind.Procurement, "Source the remaining gap", ["logistics"]);
        if (optimiser)
        {
            // Never blocks the plan: an unavailable solver is reported by the step and the heuristic options stand.
            d.AddTask("optimise", AgentKind.Logistics, "Optimise transfers (OR-Tools)", ["projection"], budgetMs: 45_000, maxAttempts: 1);
            d.AddTask("finance", AgentKind.Finance, "Cost and compare options", ["logistics", "procurement", "optimise"]);
        }
        else d.AddTask("finance", AgentKind.Finance, "Cost and compare options", ["logistics", "procurement"]);
        d.AddTask("plan", AgentKind.Supervisor, "Recommend a plan", ["finance"]);
    }

    /// <summary>Tasks that do not apply to an intent are skipped (not failed), with the reason.</summary>
    public static string? SkipReason(string key, DirectiveRequirements r) =>
        key == "procurement" && r.Intent == "rebalance" ? "Rebalancing moves existing stock only; no purchasing." : null;

    public static AgentResult Run(string key, WorkforceRun run, CancellationToken ct)
    {
        ResetFor(key, run);
        return Dispatch(key, run, ct);
    }

    /// <summary>Clears whatever a previous (failed) attempt of the same task left behind, so retries start clean.</summary>
    private static void ResetFor(string key, WorkforceRun run)
    {
        switch (key)
        {
            case "scope": run.Scope.Clear(); run.ScopeIds.Clear(); break;
            case "projection": run.Risks.Clear(); run.Baseline = []; break;
            case "logistics": run.Options.RemoveAll(o => o.Key != WorkforceOptimiser.OptionKey); break;
            case "procurement": run.Options.RemoveAll(o => o.Key == "expedite_spot"); break;
            case "finance": foreach (var o in run.Options) o.Evaluation = null; break;
            case "plan": run.Plan = null; break;
        }
    }

    private static AgentResult Dispatch(string key, WorkforceRun run, CancellationToken ct) => key switch
    {
        "scope" => Scope(run),
        "forecast" => Forecast(run),
        "projection" => Projection(run, ct),
        "logistics" => Logistics(run, ct),
        "procurement" => Procurement(run),
        "finance" => Finance(run, ct),
        "plan" => PlanResult(run),
        _ => throw new AgentRejection($"No agent handles task '{key}'."),
    };

    // ── Supervisor: scope ─────────────────────────────────────────────────────────────────────────────────
    private static AgentResult Scope(WorkforceRun run)
    {
        var r = run.Requirements;
        var sites = r.WarehouseCodes.Count == 0
            ? run.Network.Warehouses.Values.ToList()
            : run.Network.Warehouses.Values.Where(w => r.WarehouseCodes.Contains(w.Code, StringComparer.OrdinalIgnoreCase)).ToList();
        if (r.Intent == "rebalance" && r.WarehouseCodes.Count == 0) sites = sites.Where(w => w.Kind == WarehouseKind.Regional).ToList();
        var siteIds = sites.Select(w => w.Id).ToHashSet();

        run.Scope.AddRange(run.Network.Balances.Where(b =>
        {
            if (!siteIds.Contains(b.WarehouseId)) return false;
            var p = run.ProductOf(b);
            if (r.Skus.Count > 0) return r.Skus.Contains(p.Sku, StringComparer.OrdinalIgnoreCase);
            return r.Categories.Count == 0 || r.Categories.Contains(p.Category.ToString(), StringComparer.OrdinalIgnoreCase);
        }));
        if (run.Scope.Count == 0) throw new AgentRejection("Nothing in this workspace matches the directive's sites and products.");
        run.ScopeIds.UnionWith(run.Scope.Select(b => b.Id));

        var skuCount = run.Scope.Select(b => b.ProductId).Distinct().Count();
        var siteCodes = sites.Select(s => s.Code).Order().ToList();
        return new AgentResult($"{run.Scope.Count} stock positions: {skuCount} SKUs across {string.Join(", ", siteCodes)}.",
            new { Positions = run.Scope.Count, Skus = skuCount, Sites = siteCodes, run.Requirements.Categories, SkuFilter = run.Requirements.Skus,
                  run.Horizon, SimulationTime = run.SimulationTime });
    }

    // ── Demand agent ──────────────────────────────────────────────────────────────────────────────────────
    private static AgentResult Forecast(WorkforceRun run)
    {
        var daily = Enumerable.Range(0, run.Horizon)
            .Select(d => Math.Round(run.Scope.Sum(b => SupplyProjection.DailyDemand(b, run.SimulationTime, d, run.Surge)), 0)).ToList();
        var byWarehouse = run.Scope.GroupBy(b => b.WarehouseId)
            .Select(g => new
            {
                Code = run.CodeOf(g.Key),
                Units = Math.Round(g.Sum(b => Enumerable.Range(0, run.Horizon).Sum(d => SupplyProjection.DailyDemand(b, run.SimulationTime, d, run.Surge))), 0),
            })
            .OrderByDescending(x => x.Units).ToList();
        var total = daily.Sum();
        var surgeText = run.Surge > 0 ? $" including a {run.Surge:0.#}% surge" : "";
        return new AgentResult($"{total:N0} units expected over {run.Horizon} days{surgeText}.",
            new
            {
                run.Horizon, SurgePercent = run.Surge, TotalUnits = total, Daily = daily, ByWarehouse = byWarehouse,
                Method = "Average daily demand per position × 1.15 on weekends × (1 + surge). Simulated actuals vary ±30% day to day.",
            });
    }

    // ── Inventory agent ───────────────────────────────────────────────────────────────────────────────────
    private static AgentResult Projection(WorkforceRun run, CancellationToken ct)
    {
        run.Baseline = SupplyProjection.Run(run.Network, run.ScopeIds, run.SimulationTime, run.Horizon, run.Surge, null, ct);
        foreach (var b in run.Scope)
        {
            var o = run.Baseline[b.Id];
            if (o.SafetyBreachDay is null) continue;
            var p = run.ProductOf(b);
            run.Risks.Add(new PositionRiskDto(b.WarehouseId, run.CodeOf(b.WarehouseId), b.ProductId, p.Sku, p.Name, o.Available, o.Inbound,
                o.Forecast, b.SafetyStock, o.SafetyBreachDay, o.StockoutDay, o.Shortfall, o.LostUnits));
        }
        run.Risks.Sort((a, b) => (a.StockoutDay ?? 999, a.SafetyBreachDay ?? 999, -a.ProjectedLostUnits)
            .CompareTo((b.StockoutDay ?? 999, b.SafetyBreachDay ?? 999, -b.ProjectedLostUnits)));

        var stockouts = run.Risks.Count(x => x.StockoutDay is not null);
        var lost = run.Scope.Sum(b => run.Baseline[b.Id].LostUnits);
        var summary = run.Risks.Count == 0
            ? $"No position falls below safety stock within {run.Horizon} days, assuming the nightly linehaul continues."
            : $"{run.Risks.Count} positions fall below safety stock; {stockouts} stock out ({lost:N0} units of demand lost) if nothing changes.";
        return new AgentResult(summary, new
        {
            AtRisk = run.Risks.Count, Stockouts = stockouts, ProjectedLostUnits = lost, TotalShortfall = run.Risks.Sum(x => x.Shortfall),
            Risks = run.Risks.Take(50),
            Assumption = "The nightly hub → DC linehaul and the hub's standing supplier receipts continue as scheduled.",
        });
    }

    // ── Logistics agent ───────────────────────────────────────────────────────────────────────────────────
    private static AgentResult Logistics(WorkforceRun run, CancellationToken ct)
    {
        var r = run.Requirements;
        var net = run.Network;
        var baseline = new OptionDraft
        {
            Key = "baseline", Title = "Keep the current schedule",
            Description = "No extra action. The nightly linehaul and standing supplier receipts continue as planned.",
        };
        run.Options.Add(baseline);

        var needs = run.Risks.Where(x => x.Shortfall > 0 && net.Warehouses[x.WarehouseId].Kind == WarehouseKind.Regional).ToList();
        if (needs.Count == 0)
            return new AgentResult("No transfers needed: no regional position is short over the horizon.", new { Options = new[] { baseline.Key }, Moves = 0 });

        var rebalance = r.Intent == "rebalance";
        var hub = net.Hub;
        var option = new OptionDraft
        {
            Key = rebalance ? "rebalance" : "expedite",
            Title = rebalance ? "Rebalance between DCs" : "Dispatch dedicated trucks now",
            Description = "",
        };

        // Available supply per (site, product): hub stock above its reorder point; DC stock above what that DC itself needs.
        var supply = new Dictionary<(Guid Site, Guid Product), int>();
        int Supply(Guid site, Guid product)
        {
            if (supply.TryGetValue((site, product), out var s)) return s;
            var b = net.Position(site, product);
            if (b is null) return supply[(site, product)] = 0;
            var wh = net.Warehouses[site];
            if (wh.Kind == WarehouseKind.Hub) return supply[(site, product)] = rebalance ? 0 : Math.Max(0, b.Available - b.ReorderPoint);
            var inbound = net.OpenShipments.Where(x => x.DestinationWarehouseId == site && SupplyProjection.DayIndex(run.SimulationTime, x.Eta) < run.Horizon)
                .SelectMany(x => x.Lines).Where(l => l.ProductId == product).Sum(l => l.Quantity);
            var ownNeed = b.ReorderPoint + Enumerable.Range(0, run.Horizon).Sum(d => SupplyProjection.DailyDemand(b, run.SimulationTime, d, run.Surge));
            return supply[(site, product)] = Math.Max(0, (int)Math.Floor(b.Available + inbound - ownNeed));
        }

        // Allocate, most urgent first: hub first (shortest, scheduled corridor), then the nearest DC with surplus.
        var allocations = new List<(Guid From, PositionRiskDto Need, int Units)>();
        foreach (var need in needs.OrderBy(n => n.StockoutDay ?? 999).ThenBy(n => n.SafetyBreachDay ?? 999))
        {
            ct.ThrowIfCancellationRequested();
            var remaining = need.Shortfall;
            var sources = net.Warehouses.Values
                .Where(w => w.Id != need.WarehouseId && net.LaneBetween(w.Id, need.WarehouseId) is not null)
                .OrderBy(w => w.Kind == WarehouseKind.Hub ? 0 : 1).ThenBy(w => net.LaneBetween(w.Id, need.WarehouseId)!.DistanceKm);
            foreach (var src in sources)
            {
                if (remaining <= 0) break;
                var take = Math.Min(remaining, Supply(src.Id, need.ProductId));
                if (take <= 0) continue;
                supply[(src.Id, need.ProductId)] -= take;
                allocations.Add((src.Id, need, take));
                remaining -= take;
            }
            var destBalance = net.Position(need.WarehouseId, need.ProductId)!;
            if (remaining > 0) option.Residual[destBalance.Id] = remaining;
        }

        // Load trucks per corridor; what does not fit stays short.
        var usedVehicles = new HashSet<Guid>();
        foreach (var corridor in allocations.GroupBy(a => (a.From, To: a.Need.WarehouseId)))
        {
            var lane = net.LaneBetween(corridor.Key.From, corridor.Key.To)!;
            var trucks = net.FreeVehiclesAt(corridor.Key.From).Where(v => !usedVehicles.Contains(v.Id)).ToList();
            var departure = run.SimulationTime + (r.Urgent ? UrgentLoadingTime : LoadingTime);
            var eta = departure.AddHours((double)lane.TransitHours);
            var day = SupplyProjection.DayIndex(run.SimulationTime, eta);
            var departureDay = SupplyProjection.DayIndex(run.SimulationTime, departure);
            var backDay = SupplyProjection.DayIndex(run.SimulationTime, departure.AddHours((double)lane.TransitHours * 2));
            var lines = new List<MoveLineDto>();
            decimal volume = 0, value = 0, cost = 0, capacityLeft = 0;
            var truckCount = 0;

            foreach (var (_, need, units) in corridor)
            {
                var p = net.Products[need.ProductId];
                var vol = p.UnitVolumeM3 > 0 ? p.UnitVolumeM3 : 0.001m;
                var left = units;
                while (left > 0)
                {
                    if (capacityLeft < vol)
                    {
                        var next = trucks.FirstOrDefault(v => !usedVehicles.Contains(v.Id));
                        if (next is null) break;
                        usedVehicles.Add(next.Id);
                        option.Changes.VehicleFreeFrom[next.Id] = backDay;
                        truckCount++;
                        capacityLeft += next.CapacityM3;
                        cost += lane.TripCost(next.CostPerKm);
                    }
                    var fit = (int)Math.Min(left, Math.Floor(capacityLeft / vol));
                    if (fit <= 0) break;
                    left -= fit;
                    capacityLeft -= fit * vol;
                    volume += fit * vol;
                    value += fit * p.UnitCost;
                    var existing = lines.FindIndex(l => l.ProductId == p.Id);
                    if (existing >= 0) lines[existing] = lines[existing] with { Units = lines[existing].Units + fit };
                    else lines.Add(new MoveLineDto(p.Id, p.Sku, fit));
                    var destBalance = net.Position(need.WarehouseId, need.ProductId)!;
                    option.Changes.Add(destBalance.Id, day, fit);
                    option.Changes.Add(net.Position(corridor.Key.From, need.ProductId)!.Id, departureDay, -fit);
                }
                if (left > 0)
                {
                    var destBalance = net.Position(need.WarehouseId, need.ProductId)!;
                    option.Residual[destBalance.Id] = option.Residual.GetValueOrDefault(destBalance.Id) + left;
                }
            }

            if (truckCount == 0)
            {
                option.Caveats.Add($"No free truck at {run.CodeOf(corridor.Key.From)} for {run.CodeOf(corridor.Key.From)} → {run.CodeOf(corridor.Key.To)}.");
                continue;
            }
            option.Moves.Add(new PlannedMoveDto(corridor.Key.From, run.CodeOf(corridor.Key.From), corridor.Key.To, run.CodeOf(corridor.Key.To), lane.Id,
                truckCount, lines.Sum(l => l.Units), Math.Round(value, 0), Math.Round(volume, 2), departure, eta, Math.Round(cost, 0), lines));
            if (eta > run.SimulationTime.AddDays(run.Horizon)) option.Caveats.Add($"{run.CodeOf(corridor.Key.To)} delivery lands after the horizon.");
        }

        if (option.Moves.Count == 0)
        {
            var reason = rebalance ? "No DC has surplus of the short SKUs on a connected lane." : "No source has stock to spare on a connected lane.";
            return new AgentResult($"No transfer is possible. {reason}", new { Options = new[] { baseline.Key }, Moves = 0, Reason = reason });
        }

        var trucksTotal = option.Moves.Sum(m => m.Trucks);
        var unitsTotal = option.Moves.Sum(m => m.Units);
        option.Description = $"{trucksTotal} truck{(trucksTotal == 1 ? "" : "s")} leave{(trucksTotal == 1 ? "s" : "")} " +
            $"{(r.Urgent ? "within 30 minutes" : "within the hour")} carrying {unitsTotal:N0} units on {option.Moves.Count} corridor{(option.Moves.Count == 1 ? "" : "s")}.";
        var residual = option.Residual.Values.Sum();
        if (residual > 0) option.Caveats.Add($"{residual:N0} units of shortfall cannot be covered from network stock.");
        run.Options.Add(option);

        return new AgentResult($"{option.Moves.Count} corridor{(option.Moves.Count == 1 ? "" : "s")}, {trucksTotal} truck{(trucksTotal == 1 ? "" : "s")}, {unitsTotal:N0} units" +
            (residual > 0 ? $"; {residual:N0} units still short." : "; covers the shortfall."),
            new { Options = run.Options.Select(o => o.Key), option.Moves, Residual = residual, option.Caveats });
    }

    // ── Procurement agent ─────────────────────────────────────────────────────────────────────────────────
    private static AgentResult Procurement(WorkforceRun run)
    {
        var expedite = run.Options.FirstOrDefault(o => o.Key == "expedite");
        var residual = expedite?.Residual.Where(kv => kv.Value > 0).ToList() ?? [];
        if (expedite is null || residual.Count == 0)
            return new AgentResult("No purchase needed: network stock covers the shortfall.", new { Purchases = Array.Empty<object>() });

        var option = new OptionDraft { Key = "expedite_spot", Title = "Dispatch trucks and spot-buy the rest", Description = "" };
        option.Moves.AddRange(expedite.Moves);
        foreach (var kv in expedite.Changes.Stock) option.Changes.Stock[kv.Key] = kv.Value;
        foreach (var kv in expedite.Changes.VehicleFreeFrom) option.Changes.VehicleFreeFrom[kv.Key] = kv.Value;

        var arrival = run.SimulationTime + SpotLeadTime;
        var day = SupplyProjection.DayIndex(run.SimulationTime, arrival);
        foreach (var (balanceId, units) in residual)
        {
            var b = run.Network.Balances.First(x => x.Id == balanceId);
            var p = run.ProductOf(b);
            option.Purchases.Add(new PlannedPurchaseDto(b.WarehouseId, run.CodeOf(b.WarehouseId), p.Id, p.Sku, units,
                Math.Round(units * p.UnitCost * (1 + SpotPremium), 0), arrival));
            option.Changes.Add(balanceId, day, units);
        }
        if (day >= run.Horizon) option.Caveats.Add("Spot purchases arrive after the planning horizon.");
        var totalUnits = option.Purchases.Sum(x => x.Units);
        option.Description = $"{expedite.Description} Then buy {totalUnits:N0} units from suppliers for direct delivery to the DCs in 72 hours.";
        run.Options.Add(option);

        return new AgentResult($"Spot-buy {totalUnits:N0} units across {option.Purchases.Count} SKU positions for ₹{DirectiveParser.FormatInr(option.Purchases.Sum(x => x.Cost))}.",
            new { option.Purchases, Terms = $"Simulated supplier terms: direct-to-DC delivery in 72 h at a {SpotPremium:P0} premium over standard unit cost." });
    }

    // ── Finance agent ─────────────────────────────────────────────────────────────────────────────────────
    private static AgentResult Finance(WorkforceRun run, CancellationToken ct)
    {
        // Lost units and margin are reported for the directive's own positions; the benefit is measured across the whole
        // network, so an option that protects one site by starving another (hub or source DC) is charged for it.
        var balances = run.Network.Balances.ToDictionary(b => b.Id);
        decimal Margin(Guid balanceId, int units)
        {
            var p = run.ProductOf(balances[balanceId]);
            return units * (p.UnitPrice - p.UnitCost);
        }
        decimal LostMargin(Dictionary<Guid, PositionOutcome> outcomes, bool scopeOnly) =>
            outcomes.Where(kv => !scopeOnly || run.ScopeIds.Contains(kv.Key)).Sum(kv => Margin(kv.Key, kv.Value.LostUnits));

        var baselineNetworkLoss = LostMargin(run.Baseline, scopeOnly: false);
        var baselineScopeLoss = LostMargin(run.Baseline, scopeOnly: true);
        var budget = run.Requirements.BudgetInr;
        foreach (var o in run.Options)
        {
            var outcomes = o.Key == "baseline" ? run.Baseline
                : SupplyProjection.Run(run.Network, run.ScopeIds, run.SimulationTime, run.Horizon, run.Surge, o.Changes, ct);
            var lostUnits = run.Scope.Sum(b => outcomes[b.Id].LostUnits);
            var scopeLoss = LostMargin(outcomes, scopeOnly: true);
            var protectedMargin = baselineNetworkLoss - LostMargin(outcomes, scopeOnly: false);
            var sideEffect = Math.Round((baselineScopeLoss - scopeLoss) - protectedMargin, 0);
            if (sideEffect > 0)
                o.Caveats.Add($"Draws stock other sites need: ₹{DirectiveParser.FormatInr(sideEffect)} of margin is lost elsewhere in the network (already netted off).");
            var transport = o.Moves.Sum(m => m.Cost);
            var purchase = o.Purchases.Sum(x => x.Cost);
            var premium = o.Purchases.Sum(x => x.Cost - x.Units * run.Network.Products[x.ProductId].UnitCost);
            var total = transport + purchase;
            o.Evaluation = new OptionEvaluation(o.Key, transport, purchase, Math.Round(premium, 0), total, o.Moves.Sum(m => m.Units), lostUnits,
                Math.Round(scopeLoss, 0), Math.Round(protectedMargin, 0), Math.Round(protectedMargin - transport - premium, 0),
                budget is null || total <= budget);
        }

        var best = run.Options.Select(o => o.Evaluation!).OrderByDescending(e => e.NetBenefit).First();
        return new AgentResult(run.Options.Count == 1
                ? "Only the current schedule is available to evaluate."
                : $"Best net benefit: {run.Options.First(o => o.Key == best.Key).Title.ToLowerInvariant()} (₹{DirectiveParser.FormatInr(Math.Max(0, best.NetBenefit))}).",
            new
            {
                Evaluations = run.Options.Select(o => o.Evaluation), Budget = budget,
                Method = "Lost margin = projected lost units × (unit price − unit cost). Net benefit = margin protected − transport − purchase premium.",
            });
    }

    // ── Supervisor: recommendation ────────────────────────────────────────────────────────────────────────
    private static AgentResult PlanResult(WorkforceRun run)
    {
        var r = run.Requirements;
        var assumptions = new List<string>
        {
            "Daily model of the whole network: arrivals land, the hub's supplier receipt tops it up, expected demand is served, then the nightly linehaul runs (limited by hub stock above safety and by trucks back from earlier trips).",
            "Dedicated trucks are away for their round trip, and stock they carry leaves its source immediately; both effects are included when options are compared.",
            "Demand forecast = average daily demand × 1.15 at weekends" + (run.Surge > 0 ? $" × {1 + run.Surge / 100:0.##} surge" : "") + ".",
            "Transport cost = lane distance × the truck's cost per km + tolls, per trip. Lost margin uses unit price − unit cost.",
        };
        if (run.Options.Any(o => o.Purchases.Count > 0)) assumptions.Add($"Spot purchases use simulated terms: 72 h direct-to-DC at +{SpotPremium:P0}.");

        if (r.Intent == "assess" || run.Options.Count == 0)
        {
            var stockouts = run.Risks.Count(x => x.StockoutDay is not null);
            var headline = run.Risks.Count == 0
                ? $"No stock-out risk in the next {run.Horizon} days."
                : $"{run.Risks.Count} positions fall below safety stock within {run.Horizon} days; {stockouts} stock out.";
            var worst = run.Risks.FirstOrDefault();
            var rationale = worst is null ? "Current stock, inbound shipments and the nightly linehaul cover forecast demand."
                : $"Most urgent: {worst.Sku} at {worst.WarehouseCode}" + (worst.StockoutDay is { } d ? $" runs out {DayText(d)}." : $" breaches safety stock {DayText(worst.SafetyBreachDay ?? 0)}.");
            run.Plan = new PlanDto(headline, rationale, null, [], run.Risks.Select(x => x.WarehouseId).Distinct().ToList(), run.Risks.Take(25).ToList(), assumptions);
            return new AgentResult(headline, run.Plan);
        }

        var evals = run.Options.ToDictionary(o => o.Key, o => o.Evaluation!);
        var eligible = run.Options.Where(o => evals[o.Key].WithinBudget).ToList();
        var chosen = r.Urgent
            ? eligible.OrderBy(o => evals[o.Key].LostUnits).ThenBy(o => evals[o.Key].TotalCost).First()
            : eligible.OrderByDescending(o => evals[o.Key].NetBenefit).ThenBy(o => evals[o.Key].TotalCost).First();
        var baseline = evals["baseline"];
        var e = evals[chosen.Key];

        string headlineText, rationaleText;
        if (chosen.Key == "baseline")
        {
            var alternatives = run.Options.Where(o => o.Key != "baseline").ToList();
            var affordable = alternatives.Where(o => evals[o.Key].WithinBudget).OrderByDescending(o => evals[o.Key].NetBenefit).FirstOrDefault();
            var cheapest = alternatives.OrderBy(o => evals[o.Key].TotalCost).FirstOrDefault();
            if (run.Risks.Count == 0)
            {
                headlineText = "No action needed: the current schedule covers demand.";
                rationaleText = $"No position in scope falls below safety stock in the next {run.Horizon} days with current stock, inbound shipments and the nightly linehaul.";
            }
            else if (baseline.LostUnits == 0)
            {
                headlineText = $"Keep the current schedule: {run.Risks.Count} position{(run.Risks.Count == 1 ? " dips" : "s dip")} into safety stock, but none run out.";
                rationaleText = "The nightly linehaul refills them before demand is lost, so extra spend protects no margin in this projection." +
                    (affordable is not null ? $" {affordable.Title} would top them up for ₹{DirectiveParser.FormatInr(evals[affordable.Key].TotalCost)} if you want the buffer anyway." : "");
            }
            else if (affordable is null && cheapest is not null)
            {
                headlineText = "Keep the current schedule: every intervention exceeds the budget.";
                rationaleText = $"The cheapest intervention ({cheapest.Title.ToLowerInvariant()}) costs ₹{DirectiveParser.FormatInr(evals[cheapest.Key].TotalCost)} against a ₹{DirectiveParser.FormatInr(r.BudgetInr ?? 0)} budget. " +
                    $"Without it, {baseline.LostUnits:N0} units of demand go unserved (₹{DirectiveParser.FormatInr(baseline.LostMargin)} margin).";
            }
            else if (affordable is not null)
            {
                var a = evals[affordable.Key];
                headlineText = "Keep the current schedule: extra action costs more than it protects.";
                rationaleText = $"{affordable.Title} protects ₹{DirectiveParser.FormatInr(a.MarginProtected)} of margin but costs ₹{DirectiveParser.FormatInr(a.TransportCost + a.PurchasePremium)} in transport and supplier premium. " +
                    $"{baseline.LostUnits:N0} units of demand (₹{DirectiveParser.FormatInr(baseline.LostMargin)} margin) are projected to go unserved.";
            }
            else
            {
                headlineText = $"Keep the current schedule: no transfer or purchase can close the gap.";
                rationaleText = $"{baseline.LostUnits:N0} units of demand (₹{DirectiveParser.FormatInr(baseline.LostMargin)} margin) are projected to go unserved; no site has stock to spare and no truck is free.";
            }
        }
        else
        {
            var trucks = chosen.Moves.Sum(m => m.Trucks);
            var corridors = string.Join(", ", chosen.Moves.Select(m => $"{m.FromCode} → {m.ToCode}"));
            headlineText = $"{chosen.Title}: {trucks} truck{(trucks == 1 ? "" : "s")} on {corridors}" +
                (chosen.Purchases.Count > 0 ? $", plus {chosen.Purchases.Sum(p => p.Units):N0} units spot-bought" : "") + ".";
            rationaleText = $"Cuts lost demand from {baseline.LostUnits:N0} to {e.LostUnits:N0} units, protecting ₹{DirectiveParser.FormatInr(e.MarginProtected)} of margin " +
                $"for ₹{DirectiveParser.FormatInr(e.TotalCost)} committed (net benefit ₹{DirectiveParser.FormatInr(e.NetBenefit)})" +
                (r.Urgent ? ". Chosen for speed, as the directive is urgent." : ".");
        }

        var options = run.Options.Select(o =>
        {
            var v = evals[o.Key];
            return new PlanOptionDto(o.Key, o.Title, o.Description, o.Moves, o.Purchases, v.TransportCost, v.PurchaseCost, v.TotalCost, v.UnitsMoved,
                v.LostUnits, v.LostMargin, v.MarginProtected, v.NetBenefit, v.WithinBudget, o.Key == chosen.Key, o.Caveats);
        }).ToList();
        var affected = run.Risks.Select(x => x.WarehouseId).Concat(chosen.Moves.SelectMany(m => new[] { m.FromWarehouseId, m.ToWarehouseId })).Distinct().ToList();
        run.Plan = new PlanDto(headlineText, rationaleText, chosen.Key, options, affected, run.Risks.Take(25).ToList(), assumptions);
        return new AgentResult(headlineText, run.Plan);
    }

    private static string DayText(int day) => day switch { 0 => "today", 1 => "tomorrow", _ => $"in {day} days" };
}
