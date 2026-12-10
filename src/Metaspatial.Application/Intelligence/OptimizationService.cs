using System.Security.Cryptography;
using System.Text.Json;
using Metaspatial.Application.Abstractions;
using Metaspatial.Application.Access;
using Metaspatial.Application.Directives;
using Metaspatial.Application.Proposals;
using Metaspatial.Contracts;
using Metaspatial.Contracts.Directives;
using Metaspatial.Contracts.Intelligence;
using Metaspatial.Domain.Audit;
using Metaspatial.Domain.Common;
using Metaspatial.Domain.Intelligence;
using Metaspatial.Domain.Logistics;
using Microsoft.EntityFrameworkCore;

namespace Metaspatial.Application.Intelligence;

/// <summary>
/// Builds an optimisation problem from the workspace's records and a completed forecast, has the ML service solve it
/// (OR-Tools CP-SAT), and stores the result with the exact input, its fingerprint, the solver status and whether optimality
/// was proven. Nothing is changed in the network: transfer and procurement plans become proposals that go through the
/// approvals workflow (limits, segregation of duties, re-validation at execution). Logistics runs are advisory.
/// </summary>
public sealed class OptimizationService(IAppDbContext db, ITenantContext tenant, IMlService ml, IAuditLog audit, WorkspaceClock clock)
{
    public const int MaxPositions = 20_000;
    private static readonly JsonSerializerOptions Json = DirectiveService.Json;
    private static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web) { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    // Wire payloads (snake_case on the wire).
    private sealed record WSite(string Id, string? Code, double? CapacityM3, double UsedM3);
    private sealed record WProduct(string Id, string? Sku, double UnitVolumeM3, double UnitMargin, double? UnitCost);
    private sealed record WPosition(string SiteId, string ProductId, double Available, double Inbound, double SafetyStock, double ForecastUnits);
    private sealed record WLane(string Id, string From, string To, double DistanceKm, double TransitHours, double Toll, bool Closed);
    private sealed record WVehicle(string Id, string SiteId, double CapacityM3, double CostPerKm, double AvailableFromHours);
    private sealed record WTransfers(int HorizonDays, List<WSite> Sites, List<WProduct> Products, List<WPosition> Positions, List<WLane> Lanes,
        List<WVehicle> Vehicles, bool RequireFullCoverage, bool IncludeAlternatives, double TimeLimitSeconds, int Seed);
    private sealed record WNeed(string SiteId, string? SiteCode, string ProductId, string? Sku, string? Category, int Units, int NeedByDays, double UnitCost,
        double UnitMargin);
    private sealed record WSupplier(string Id, string? Code, List<string> Categories, int LeadTimeDays, double PriceIndex, int MinOrderUnits, int? CapacityUnits,
        double OrderCost, double OnTimeRate);
    private sealed record WProcurement(List<WNeed> Needs, List<WSupplier> Suppliers, double? Budget, bool RequireFullCoverage, bool IncludeAlternatives,
        double TimeLimitSeconds, int Seed);
    private sealed record WRequest(string Id, string Origin, string Destination, double VolumeM3, double ReadyHours, double DeliverByHours);
    private sealed record WLogistics(List<WRequest> Requests, List<WVehicle> Vehicles, List<WLane> Lanes, bool IncludeAlternatives, double TimeLimitSeconds,
        int Seed);

    /// <summary>Lookups for turning solver ids back into records.</summary>
    private sealed record Names(Dictionary<Guid, string> Sites, Dictionary<Guid, (string Sku, decimal Cost, decimal Volume)> Products,
        Dictionary<Guid, (string Code, decimal TransitHours)> Lanes, Dictionary<Guid, string> Vehicles, Dictionary<Guid, string> Suppliers,
        Dictionary<Guid, string> Shipments);

    public async Task<OptimizationRunDto> CreateAsync(CreateOptimizationRequest req, CancellationToken ct)
    {
        if (!ml.Enabled) throw new MlUnavailableException("The ML service is not configured, so optimisation cannot run. Everything else keeps working.");
        if (!Enum.TryParse<OptimizationKind>(req.Kind, true, out var kind) || !Enum.IsDefined(kind))
            throw new DomainException("Kind must be transfers, procurement or logistics.");
        if (req.SupplierTerms is { Count: > 500 }) throw new DomainException("At most 500 supplier terms.");
        foreach (var t in req.SupplierTerms ?? [])
        {
            if (t.MinOrderUnits < 0 || t.CapacityUnits < 0 || t.OrderCost < 0) throw new DomainException("Supplier terms cannot be negative.");
            if (t.CapacityUnits is { } cap && t.MinOrderUnits > cap) throw new DomainException("A supplier's minimum order cannot exceed its capacity.");
        }

        Domain.Intelligence.ForecastRun? forecast = null;
        if (kind != OptimizationKind.Logistics)
        {
            forecast = req.ForecastRunId is { } fid
                ? await db.ForecastRuns.AsNoTracking().SingleOrDefaultAsync(r => r.Id == fid, ct) ?? throw new NotFoundException("Forecast run not found.")
                : await db.ForecastRuns.AsNoTracking().Where(r => r.Status == RunStatus.Completed).OrderByDescending(r => r.CompletedAt).FirstOrDefaultAsync(ct)
                  ?? throw new DomainException("Run a demand forecast first: transfer and procurement optimisation plan against forecast demand.");
            if (forecast.Status != RunStatus.Completed) throw new DomainException($"{forecast.Number} has not completed.");
        }

        var time = await clock.GetAsync(ct);
        var user = tenant.UserId ?? throw new ForbiddenException("A signed-in user is required.");
        var run = new OptimizationRun(tenant.RequireWorkspace(), $"OPT-{await db.OptimizationRuns.CountAsync(ct) + 1:0000}", kind, forecast?.Id,
            forecast?.HorizonDays ?? 2, req.RequireFullCoverage, req.Budget, req.TimeLimitSeconds,
            JsonSerializer.Serialize(new { req.SupplierTerms }, Json), user, tenant.ActorName, time.Now);
        db.OptimizationRuns.Add(run);

        object payload;
        Names names;
        string summary;
        switch (kind)
        {
            case OptimizationKind.Transfers: (payload, names, summary) = await TransfersInputAsync(run, forecast!, time.Now, ct); break;
            case OptimizationKind.Procurement: (payload, names, summary) = await ProcurementInputAsync(run, forecast!, req.SupplierTerms ?? [], ct); break;
            default: (payload, names, summary) = await LogisticsInputAsync(run, time.Now, ct); break;
        }
        var inputJson = JsonSerializer.Serialize(payload, payload.GetType(), Wire);
        run.SetInput(inputJson, Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(inputJson))), summary);

        try
        {
            using var input = JsonDocument.Parse(inputJson);
            var result = await ml.OptimiseAsync(kind.ToString().ToLowerInvariant(), input.RootElement, ct);
            string? version = null;
            try { version = (await ml.InfoAsync(ct)).ServiceVersion; } catch (MlUnavailableException) { }
            Complete(run, result, names, time.Now, version);
            await Governance.GovernanceService.TouchAsync(db, $"ortools-cpsat-{kind.ToString().ToLowerInvariant()}", version ?? "unreported", "optimizer",
                $"OR-Tools CP-SAT ({kind.ToString().ToLowerInvariant()})", "Constraint-programming solver in the internal ML service; optimality is claimed only when the solver proves it.", time.Now, ct);
            audit.Record("optimization.run", "OptimizationRun", run.Id.ToString(), AuditOutcome.Success,
                after: new { run.Number, kind = run.Kind.ToString(), run.SolverStatus, run.ProvenOptimal, run.TotalCost, run.InputFingerprint });
        }
        catch (Exception ex) when (ex is MlUnavailableException or MlRejectedException)
        {
            run.Fail(clock.UtcNow, ex is MlRejectedException r && r.Problems.Count > 0 ? $"{ex.Message} {string.Join("; ", r.Problems)}" : ex.Message);
            audit.Record("optimization.run", "OptimizationRun", run.Id.ToString(), AuditOutcome.Failed, detail: run.Error, after: new { run.Number });
            await SaveAsync(ct);
            throw;
        }
        await SaveAsync(ct);
        return await GetAsync(run.Id, ct);
    }

    private async Task SaveAsync(CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException ex) when (ex is not DbUpdateConcurrencyException)
        {
            throw new ConflictException("Another optimisation was recorded at the same moment. Please try again.");
        }
    }

    // ── Inputs ───────────────────────────────────────────────────────────────────────────────────────────

    private async Task<(object, Names, string)> TransfersInputAsync(OptimizationRun run, Domain.Intelligence.ForecastRun forecast, DateTimeOffset now,
        CancellationToken ct)
    {
        var balances = await db.InventoryBalances.AsNoTracking().Include(b => b.Product).ToListAsync(ct);
        if (balances.Count == 0) throw new DomainException("There are no stock positions to optimise.");
        if (balances.Count > MaxPositions) throw new DomainException($"{balances.Count:N0} positions exceed the {MaxPositions:N0} a run can take.");
        var series = await db.ForecastSeries.AsNoTracking().Where(s => s.RunId == forecast.Id)
            .ToDictionaryAsync(s => (s.WarehouseId, s.ProductId), s => s.ForecastUnits, ct);
        var warehouses = await db.Warehouses.AsNoTracking().ToListAsync(ct);
        var lanes = await db.TransportLanes.AsNoTracking().ToListAsync(ct);
        var vehicles = await FreeVehiclesAsync(ct);
        var today = ForecastService.IstDate(now);
        var arrivals = await ForecastService.InboundAsync(db, balances.Select(b => b.WarehouseId).Distinct().ToList(),
            balances.Select(b => b.ProductId).Distinct().ToList(), today, ct);

        var usable = balances.Where(b => b.Product is { UnitVolumeM3: > 0 }).ToList();
        var products = usable.Select(b => b.Product!).DistinctBy(p => p.Id).ToList();
        var fallback = 0;
        var positions = usable.Select(b =>
        {
            decimal demand;
            if (series.TryGetValue((b.WarehouseId, b.ProductId), out var f)) demand = f;
            else { demand = b.AverageDailyDemand * run.HorizonDays; fallback++; }
            var inbound = arrivals.TryGetValue((b.WarehouseId, b.ProductId), out var a) ? a.Where(kv => kv.Key < run.HorizonDays).Sum(kv => kv.Value) : 0;
            return new WPosition(Id(b.WarehouseId), Id(b.ProductId), b.Available, inbound, b.SafetyStock, (double)Math.Max(0, demand));
        }).ToList();
        var used = usable.GroupBy(b => b.WarehouseId).ToDictionary(g => g.Key, g => g.Sum(b => b.OnHand * b.Product!.UnitVolumeM3));

        var payload = new WTransfers(run.HorizonDays,
            warehouses.Select(w => new WSite(Id(w.Id), w.Code, w.CapacityM3 > 0 ? (double)w.CapacityM3 : null, (double)used.GetValueOrDefault(w.Id))).ToList(),
            products.Select(p => new WProduct(Id(p.Id), p.Sku, (double)p.UnitVolumeM3, (double)Math.Max(0, p.UnitPrice - p.UnitCost), (double)p.UnitCost)).ToList(),
            positions,
            BothWays(lanes),
            vehicles.Select(v => new WVehicle(Id(v.Id), Id(v.CurrentWarehouseId!.Value), (double)v.CapacityM3, (double)v.CostPerKm, 0)).ToList(),
            run.RequireFullCoverage, true, run.TimeLimitSeconds, 0);

        var summary = $"{positions.Count:N0} positions at {warehouses.Count} sites, {lanes.Count} lanes ({lanes.Count(l => l.IsDisrupted)} disrupted), " +
                      $"{vehicles.Count} free trucks. Demand from {forecast.Number} ({run.HorizonDays} days)" +
                      (fallback > 0 ? $"; {fallback:N0} positions without a forecast use their recorded average daily demand × {run.HorizonDays} days" : "") +
                      (balances.Count > usable.Count ? $"; {balances.Count - usable.Count:N0} positions skipped because the product has no unit volume" : "") + ".";
        return (payload, await NamesAsync(ct), summary);
    }

    private async Task<(object, Names, string)> ProcurementInputAsync(OptimizationRun run, Domain.Intelligence.ForecastRun forecast,
        IReadOnlyList<SupplierTermsDto> terms, CancellationToken ct)
    {
        var rows = await db.ForecastSeries.AsNoTracking().Where(s => s.RunId == forecast.Id && s.RecommendedOrderUnits > 0)
            .Join(db.Products.AsNoTracking(), s => s.ProductId, p => p.Id, (s, p) => new { s, p })
            .Join(db.Warehouses.AsNoTracking(), x => x.s.WarehouseId, w => w.Id, (x, w) => new { x.s, x.p, w.Code })
            .ToListAsync(ct);
        var priced = rows.Where(x => x.p.UnitCost > 0).ToList();
        if (priced.Count == 0)
            throw new DomainException($"{forecast.Number} recommends no orders (or the products have no unit cost), so there is nothing to buy.");
        var suppliers = await db.Suppliers.AsNoTracking().ToListAsync(ct);
        if (suppliers.Count == 0) throw new DomainException("Add suppliers (Procurement or Master data) before optimising purchases.");
        var byId = terms.ToDictionary(t => t.SupplierId);
        if (byId.Keys.Except(suppliers.Select(s => s.Id)).Any()) throw new DomainException("Supplier terms name a supplier that is not in this workspace.");

        var needs = priced.Select(x => new WNeed(Id(x.s.WarehouseId), x.Code, Id(x.p.Id), x.p.Sku, x.p.Category, x.s.RecommendedOrderUnits,
            // The recommended quantity covers lead time + review period, so it is needed by the end of that window. Suppliers slower than that are excluded by the solver.
            x.s.LeadTimeDays + ForecastService.ReviewPeriodDays,
            (double)x.p.UnitCost, (double)Math.Max(0, x.p.UnitPrice - x.p.UnitCost))).ToList();
        var payload = new WProcurement(needs,
            suppliers.Select(s =>
            {
                var t = byId.GetValueOrDefault(s.Id);
                return new WSupplier(Id(s.Id), s.Code, s.Categories, s.LeadTimeDays, (double)s.PriceIndex, t?.MinOrderUnits ?? 0, t?.CapacityUnits,
                    (double)(t?.OrderCost ?? 0), (double)s.Reliability);
            }).ToList(),
            run.Budget is { } b ? (double)b : null, run.RequireFullCoverage, true, run.TimeLimitSeconds, 0);
        var summary = $"{needs.Count:N0} recommended orders from {forecast.Number}, {suppliers.Count} suppliers ({terms.Count} with entered terms)" +
                      (run.Budget is { } bb ? $", budget ₹{bb:N0}" : ", no budget") +
                      (rows.Count > priced.Count ? $"; {rows.Count - priced.Count} skipped because the product has no unit cost" : "") + ".";
        return (payload, await NamesAsync(ct), summary);
    }

    private async Task<(object, Names, string)> LogisticsInputAsync(OptimizationRun run, DateTimeOffset now, CancellationToken ct)
    {
        var planned = await db.Shipments.AsNoTracking().Include(s => s.Lines).Where(s => s.Status == ShipmentStatus.Planned).ToListAsync(ct);
        if (planned.Count == 0) throw new DomainException("There are no planned shipments to assign trucks to.");
        var volumes = await db.Products.AsNoTracking().ToDictionaryAsync(p => p.Id, p => p.UnitVolumeM3, ct);
        var lanes = await db.TransportLanes.AsNoTracking().ToListAsync(ct);
        var plannedVehicles = planned.Select(s => s.VehicleId).ToHashSet();
        // The trucks already on these planned shipments can be reassigned; trucks on loading shipments cannot.
        var fleet = await db.Vehicles.AsNoTracking().Where(v => v.CurrentWarehouseId != null
            && (v.Status == VehicleStatus.Available || plannedVehicles.Contains(v.Id))).ToListAsync(ct);
        var loading = await db.Shipments.AsNoTracking().Where(s => s.Status == ShipmentStatus.Loading).Select(s => s.VehicleId).ToListAsync(ct);
        fleet = fleet.Where(v => !loading.Contains(v.Id)).ToList();

        var skipped = 0;
        var requests = new List<WRequest>();
        foreach (var s in planned)
        {
            var volume = s.Lines.Sum(l => l.Quantity * volumes.GetValueOrDefault(l.ProductId));
            var deliverBy = (s.Eta - now).TotalHours;
            if (volume <= 0 || deliverBy <= 0) { skipped++; continue; }
            requests.Add(new WRequest(Id(s.Id), Id(s.OriginWarehouseId), Id(s.DestinationWarehouseId), (double)volume,
                Math.Max(0, (s.PlannedDeparture - now).TotalHours), deliverBy));
        }
        if (requests.Count == 0) throw new DomainException("Every planned shipment is already past its ETA or has no volume; nothing to assign.");
        var payload = new WLogistics(requests,
            fleet.Select(v => new WVehicle(Id(v.Id), Id(v.CurrentWarehouseId!.Value), (double)v.CapacityM3, (double)v.CostPerKm, 0)).ToList(),
            BothWays(lanes), true, run.TimeLimitSeconds, 0);
        var summary = $"{requests.Count} planned shipments (deliver by their current ETA), {fleet.Count} assignable trucks, {lanes.Count} lanes" +
                      (skipped > 0 ? $"; {skipped} skipped (past ETA or no volume)" : "") + ".";
        return (payload, await NamesAsync(ct), summary);
    }

    private async Task<List<Vehicle>> FreeVehiclesAsync(CancellationToken ct)
    {
        ShipmentStatus[] queued = [ShipmentStatus.Planned, ShipmentStatus.Loading];
        var promised = await db.Shipments.AsNoTracking().Where(s => queued.Contains(s.Status)).Select(s => s.VehicleId).ToListAsync(ct);
        return await db.Vehicles.AsNoTracking()
            .Where(v => v.Status == VehicleStatus.Available && v.CurrentWarehouseId != null && !promised.Contains(v.Id)).ToListAsync(ct);
    }

    private async Task<Names> NamesAsync(CancellationToken ct) => new(
        await db.Warehouses.AsNoTracking().ToDictionaryAsync(w => w.Id, w => w.Code, ct),
        (await db.Products.AsNoTracking().Select(p => new { p.Id, p.Sku, p.UnitCost, p.UnitVolumeM3 }).ToListAsync(ct))
            .ToDictionary(p => p.Id, p => (p.Sku, p.UnitCost, p.UnitVolumeM3)),
        (await db.TransportLanes.AsNoTracking().Select(l => new { l.Id, l.Corridor, l.TransitHours }).ToListAsync(ct))
            .ToDictionary(l => l.Id, l => (l.Corridor, l.TransitHours)),
        await db.Vehicles.AsNoTracking().ToDictionaryAsync(v => v.Id, v => v.Registration, ct),
        await db.Suppliers.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.Code, ct),
        await db.Shipments.AsNoTracking().Where(s => s.Status == ShipmentStatus.Planned).ToDictionaryAsync(s => s.Id, s => s.Number, ct));

    private static string Id(Guid g) => g.ToString("N");

    /// <summary>A lane record runs both ways, so the solver gets each direction; the reverse carries the suffix "-r".</summary>
    private static List<WLane> BothWays(IEnumerable<Domain.Network.TransportLane> lanes) => lanes.SelectMany(l => new[]
    {
        new WLane(Id(l.Id), Id(l.OriginWarehouseId), Id(l.DestinationWarehouseId), (double)l.DistanceKm, (double)l.TransitHours, (double)l.TollPerTrip, l.IsDisrupted),
        new WLane(Id(l.Id) + "-r", Id(l.DestinationWarehouseId), Id(l.OriginWarehouseId), (double)l.DistanceKm, (double)l.TransitHours, (double)l.TollPerTrip, l.IsDisrupted),
    }).ToList();

    // ── Results ──────────────────────────────────────────────────────────────────────────────────────────

    private static void Complete(OptimizationRun run, JsonElement r, Names names, DateTimeOffset now, string? version)
    {
        var status = Str(r, "status") ?? "UNKNOWN";
        List<PlanOptionDto>? plans = null;
        if (run.Kind != OptimizationKind.Logistics)
        {
            plans = [];
            if (status is "OPTIMAL" or "FEASIBLE")
            {
                var main = ToPlan(run, r, "optimal", run.RequireFullCoverage ? "Optimised plan covering every need" : "Optimised plan", names, now, true);
                if (main is not null) plans.Add(main);
                if (r.TryGetProperty("alternatives", out var alts))
                    foreach (var a in alts.EnumerateArray())
                        if (a.TryGetProperty("result", out var ar) && ar.ValueKind == JsonValueKind.Object
                            && ToPlan(run, ar, Str(a, "key") ?? "alternative", Str(a, "title") ?? "Alternative", names, now, false) is { } alt)
                            plans.Add(alt);
            }
        }
        var total = Dec(r, run.Kind == OptimizationKind.Logistics ? "transport_cost" : "total_cost");
        var baseline = r.TryGetProperty("baseline", out var bl) ? Dec(bl, run.Kind == OptimizationKind.Logistics ? "transport_cost" : "total_cost") : null;
        run.Complete(now, status, Bool(r, "proven_optimal"), Dec(r, "gap"), Dec(r, "objective"), Dec(r, "best_bound"), total, baseline,
            Dec(r, "expected_savings"), Str(r, "explanation"), Dec(r, "wall_time_s"), version, r.GetRawText(),
            plans is null ? null : JsonSerializer.Serialize(plans, Json));
    }

    private static PlanOptionDto? ToPlan(OptimizationRun run, JsonElement r, string key, string title, Names n, DateTimeOffset now, bool recommended)
    {
        var caveats = new List<string>();
        if (!Bool(r, "proven_optimal"))
            caveats.Add($"Not proven optimal: the best plan found within {run.TimeLimitSeconds} s (gap {Dec(r, "gap") ?? 0:P1}).");
        var moves = new List<PlannedMoveDto>();
        var purchases = new List<PlannedPurchaseDto>();
        decimal lostMargin = Dec(r, "lost_margin") ?? 0;
        var lostUnits = 0;

        if (run.Kind == OptimizationKind.Transfers)
        {
            foreach (var m in Arr(r, "moves"))
            {
                var lane = G(Str(m, "lane_id"));
                var from = G(Str(m, "from"));
                var to = G(Str(m, "to"));
                var lines = Arr(m, "lines").Select(l => (Product: G(Str(l, "product_id")), Units: Int(l, "units"))).ToList();
                var transit = n.Lanes.TryGetValue(lane, out var ln) ? ln.TransitHours : (decimal)(Dbl(m, "transit_hours") ?? 0);
                moves.Add(new PlannedMoveDto(from, Code(n.Sites, from), to, Code(n.Sites, to), lane, Arr(m, "vehicle_ids").Count(),
                    lines.Sum(l => l.Units), lines.Sum(l => l.Units * (n.Products.TryGetValue(l.Product, out var p) ? p.Cost : 0)),
                    Dec(m, "volume_m3") ?? 0, now, now.AddHours((double)transit), Dec(m, "transport_cost") ?? 0,
                    lines.Select(l => new MoveLineDto(l.Product, n.Products.TryGetValue(l.Product, out var p) ? p.Sku : "?", l.Units)).ToList()));
            }
            lostUnits = Arr(r, "shortages").Sum(s => Int(s, "units"));
            caveats.Add("Trucks are matched again at execution against the fleet as it is then (largest free trucks at the source first).");
        }
        else
        {
            foreach (var o in Arr(r, "orders"))
            {
                var site = G(Str(o, "site_id"));
                var product = G(Str(o, "product_id"));
                var supplier = G(Str(o, "supplier_id"));
                var units = Int(o, "units");
                purchases.Add(new PlannedPurchaseDto(site, Code(n.Sites, site), product, n.Products.TryGetValue(product, out var p) ? p.Sku : "?", units,
                    (Dec(o, "goods_cost") ?? 0) + (Dec(o, "order_cost") ?? 0), now.AddDays(Int(o, "lead_time_days")), supplier, Code(n.Suppliers, supplier)));
            }
            lostUnits = Arr(r, "shortfall").Sum(s => Int(s, "units"));
            if (purchases.Any(p => p.Units > 0) && Arr(r, "orders").Any(o => Int(o, "excess_units") > 0))
                caveats.Add("Some lines buy above the need because of a supplier's minimum order; the holding cost of the excess is in the objective.");
        }
        if (moves.Count == 0 && purchases.Count == 0) return null;

        var transport = moves.Sum(m => m.Cost);
        var purchase = purchases.Sum(p => p.Cost);
        var baselineLost = r.TryGetProperty("baseline", out var b) ? Dec(b, "lost_margin") ?? 0 : 0;
        var protectedMargin = Math.Max(0, baselineLost - lostMargin);
        var net = Dec(r, "expected_savings") ?? protectedMargin - transport;
        var within = run.Budget is not { } budget || transport + purchase <= budget;
        var description = Str(r, "explanation") ?? title;
        return new PlanOptionDto(key, title, description.Length > 1000 ? description[..1000] : description, moves, purchases, transport, purchase,
            transport + purchase, moves.Sum(m => m.Units), lostUnits, lostMargin, protectedMargin, net, within, recommended, caveats);
    }

    // ── Queries ──────────────────────────────────────────────────────────────────────────────────────────

    public async Task<PagedResult<OptimizationRunSummaryDto>> ListAsync(int? page, int? pageSize, CancellationToken ct)
    {
        var q = new PageQuery(page ?? 1, pageSize ?? 20);
        var total = await db.OptimizationRuns.CountAsync(ct);
        var runs = await db.OptimizationRuns.AsNoTracking().OrderByDescending(r => r.CreatedAt)
            .Skip((q.SafePage - 1) * q.SafePageSize).Take(q.SafePageSize).ToListAsync(ct);
        var forecasts = await ForecastNumbersAsync(runs, ct);
        return new PagedResult<OptimizationRunSummaryDto>(runs.Select(r => Summary(r, forecasts)).ToList(), q.SafePage, q.SafePageSize, total);
    }

    public async Task<OptimizationRunDto> GetAsync(Guid id, CancellationToken ct)
    {
        var run = await db.OptimizationRuns.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException("Optimisation run not found.");
        var forecasts = await ForecastNumbersAsync([run], ct);
        var proposals = await db.Proposals.AsNoTracking().Include(p => p.Decisions).Where(p => p.OptimizationRunId == run.Id)
            .OrderByDescending(p => p.ProposedAt).ToListAsync(ct);
        var plans = run.PlansJson is null ? [] : JsonSerializer.Deserialize<List<PlanOptionDto>>(run.PlansJson, Json) ?? [];

        var r = run.ResultJson is null ? (JsonElement?)null : JsonDocument.Parse(run.ResultJson).RootElement;
        var names = await NamesAsync(ct);
        IReadOnlyList<T> List<T>(string prop, Func<JsonElement, T> map) => r is { } e ? Arr(e, prop).Select(map).ToList() : [];

        var shortages = List(run.Kind == OptimizationKind.Procurement ? "shortfall" : "shortages", s =>
        {
            var site = G(Str(s, "site_id"));
            var product = G(Str(s, "product_id"));
            return new ShortageDto(site, Code(names.Sites, site), product, names.Products.TryGetValue(product, out var p) ? p.Sku : "?", Int(s, "units"),
                Dec(s, "lost_margin") ?? 0);
        });
        var trips = List("trips", t => new LogisticsTripDto(Code(names.Vehicles, G(Str(t, "vehicle_id"))), Code(names.Sites, G(Str(t, "from"))),
            Code(names.Sites, G(Str(t, "to"))), Arr(t, "request_ids").Select(x => Code(names.Shipments, G(x.GetString()))).ToList(), Dec(t, "volume_m3") ?? 0,
            Dec(t, "utilisation"), Dec(t, "departure_hours") ?? 0, Dec(t, "arrival_hours") ?? 0, Dec(t, "cost") ?? 0));
        var unassigned = List("unassigned", u => new UnassignedDto(Code(names.Shipments, G(Str(u, "request_id"))),
            Arr(u, "reasons").Select(x => Readable(x.GetString() ?? "", names)).ToList()));
        var alternatives = List("alternatives", a => new OptimizationAlternativeDto(Str(a, "key") ?? "", Str(a, "title") ?? "", Str(a, "status") ?? "",
            Dec(a, "total_cost") ?? Dec(a, "transport_cost"), Readable(Str(a, "detail") ?? "", names),
            Arr(a, "infeasibility").Select(x => Readable(x.GetString() ?? "", names)).ToList(),
            a.TryGetProperty("result", out var res) && res.ValueKind == JsonValueKind.Object));

        var (proposable, note) = run.Kind == OptimizationKind.Logistics
            ? (false, "Truck assignment is advisory: reassign trucks on planned shipments in Logistics. It does not go through approvals because it commits no new spend.")
            : plans.Count == 0 ? (false, run.Status == RunStatus.Completed ? "There is no plan to propose (nothing to do, or the problem is infeasible)." : null)
            : (tenant.HasPermission(Domain.Access.Permissions.InventoryPropose), tenant.HasPermission(Domain.Access.Permissions.InventoryPropose)
                ? null : "Your role cannot propose plans for approval (inventory.propose).");

        return new OptimizationRunDto(Summary(run, forecasts), run.HorizonDays, run.RequireFullCoverage, run.Budget, run.TimeLimitSeconds, run.InputFingerprint,
            run.InputSummary, r is { } e1 ? Str(e1, "objective_description") : null, r is { } e2 ? Str(e2, "scope") : null,
            List("constraints", c => new OptimizationConstraintDto(Str(c, "name") ?? "", Str(c, "detail") ?? "", c.TryGetProperty("count", out var k) && k.ValueKind == JsonValueKind.Number ? k.GetInt32() : null)),
            List("assumptions", a => a.GetString() ?? ""), List("binding", b => Readable(b.GetString() ?? "", names)),
            List("infeasibility", i => Readable(i.GetString() ?? "", names)), run.Explanation is null ? null : Readable(run.Explanation, names),
            run.Objective, run.BestBound, run.SolverSeconds, run.ServiceVersion, run.Error, plans, alternatives, shortages, trips, unassigned,
            proposals.Select(ProposalService.ToSummary).ToList(), proposable, note);
    }

    private async Task<Dictionary<Guid, string>> ForecastNumbersAsync(IReadOnlyList<OptimizationRun> runs, CancellationToken ct)
    {
        var ids = runs.Where(r => r.ForecastRunId is not null).Select(r => r.ForecastRunId!.Value).Distinct().ToList();
        return await db.ForecastRuns.AsNoTracking().Where(f => ids.Contains(f.Id)).ToDictionaryAsync(f => f.Id, f => f.Number, ct);
    }

    private static OptimizationRunSummaryDto Summary(OptimizationRun r, Dictionary<Guid, string> forecasts) =>
        new(r.Id, r.Number, r.Kind.ToString(), r.Status.ToString(), r.SolverStatus, r.ProvenOptimal, r.Gap, r.TotalCost, r.BaselineCost, r.ExpectedSavings,
            r.ForecastRunId, r.ForecastRunId is { } f ? forecasts.GetValueOrDefault(f) : null, r.RequestedByName, r.CreatedAt, r.CompletedAt);

    /// <summary>The solver speaks in ids; people read codes. Replaces every known id in a message with its code.</summary>
    private static string Readable(string text, Names n)
    {
        foreach (var (id, code) in n.Sites) text = text.Replace(Id(id), code);
        foreach (var (id, p) in n.Products) text = text.Replace(Id(id), p.Sku);
        foreach (var (id, code) in n.Suppliers) text = text.Replace(Id(id), code);
        foreach (var (id, code) in n.Vehicles) text = text.Replace(Id(id), code);
        foreach (var (id, code) in n.Shipments) text = text.Replace(Id(id), code);
        return text;
    }

    private static string Code(Dictionary<Guid, string> map, Guid id) => map.GetValueOrDefault(id) ?? "?";
    private static Guid G(string? s) => Guid.TryParseExact(s is { Length: > 32 } ? s[..32] : s, "N", out var g) ? g : Guid.Empty;
    private static IEnumerable<JsonElement> Arr(JsonElement e, string p) =>
        e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray() : [];
    private static string? Str(JsonElement e, string p) => e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    private static bool Bool(JsonElement e, string p) => e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.True;
    private static double? Dbl(JsonElement e, string p) => e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
    private static decimal? Dec(JsonElement e, string p) => Dbl(e, p) is { } d && double.IsFinite(d) ? Math.Round((decimal)d, 6) : null;
    private static int Int(JsonElement e, string p) => (int)Math.Round(Dbl(e, p) ?? 0);
}
