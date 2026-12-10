using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Metaspatial.Application.Abstractions;
using Metaspatial.Application.Access;
using Metaspatial.Application.Directives;
using Metaspatial.Contracts;
using Metaspatial.Contracts.Directives;
using Metaspatial.Contracts.Intelligence;
using Metaspatial.Domain.Audit;
using Metaspatial.Domain.Common;
using Metaspatial.Domain.Intelligence;
using Metaspatial.Domain.Logistics;
using Metaspatial.Domain.Procurement;
using Microsoft.EntityFrameworkCore;

namespace Metaspatial.Application.Intelligence;

/// <summary>
/// The predictive twin: a seeded Monte Carlo projection of every stock position in scope. Each trial draws daily demand from
/// the stored forecast's uncertainty and delays each expected arrival by a delay drawn from the workspace's own delivery record.
/// With a plan, the same draws are replayed with the plan's transfers and purchases added (common random numbers), so the
/// difference is the plan's effect and not noise. Read-only: it never changes stock, orders or shipments.
/// </summary>
public sealed class RiskSimulationService(IAppDbContext db, ITenantContext tenant, IAuditLog audit, WorkspaceClock clock)
{
    public const long MaxCells = 2_000_000; // positions × trials kept for quantiles
    public const int MinDelaySamples = 5;
    public const decimal AtRiskThreshold = 0.5m;
    private static readonly JsonSerializerOptions Json = DirectiveService.Json;

    private sealed record Arrival(int Position, int Day, int Units, bool Supplier);
    private sealed class Pos
    {
        public required Guid WarehouseId; public required Guid ProductId; public required string Code; public required string Sku;
        public required int Available; public required decimal Margin; public double[] Mean = []; public double[] Sigma = [];
        public string Source = ""; public int Inbound;
    }
    private sealed record Stored(List<RiskSiteDto> Sites, List<RiskPositionDto> Positions, List<RiskDayDto> Curve, List<PlannedMoveDto> PlanMoves);

    public async Task<RiskSimulationDto> CreateAsync(CreateRiskSimulationRequest req, CancellationToken ct)
    {
        var time = await clock.GetAsync(ct);
        var now = time.Now;
        var today = ForecastService.IstDate(now);

        var forecast = req.ForecastRunId is { } fid
            ? await db.ForecastRuns.AsNoTracking().SingleOrDefaultAsync(r => r.Id == fid, ct) ?? throw new NotFoundException("Forecast run not found.")
            : await db.ForecastRuns.AsNoTracking().Where(r => r.Status == RunStatus.Completed).OrderByDescending(r => r.CompletedAt).FirstOrDefaultAsync(ct);
        if (forecast is { Status: not RunStatus.Completed }) throw new DomainException($"{forecast.Number} has not completed.");
        if (req.WarehouseId is { } wid && !await db.Warehouses.AnyAsync(w => w.Id == wid, ct)) throw new NotFoundException("Site not found.");

        // The plan to compare, if any.
        PlanOptionDto? plan = null;
        DateTimeOffset planAt = now;
        string? planLabel = null;
        if (req.ProposalId is { } pid)
        {
            var p = await db.Proposals.AsNoTracking().SingleOrDefaultAsync(x => x.Id == pid, ct) ?? throw new NotFoundException("Proposal not found.");
            plan = JsonSerializer.Deserialize<PlanOptionDto>(p.OptionJson, Json);
            planAt = p.PlannedAt;
            planLabel = $"{p.Number}: {p.Title}";
        }
        else if (req.OptimizationRunId is { } oid)
        {
            var r = await db.OptimizationRuns.AsNoTracking().SingleOrDefaultAsync(x => x.Id == oid, ct) ?? throw new NotFoundException("Optimisation run not found.");
            var plans = r.PlansJson is null ? [] : JsonSerializer.Deserialize<List<PlanOptionDto>>(r.PlansJson, Json) ?? [];
            plan = plans.SingleOrDefault(o => o.Key == (req.OptionKey ?? "optimal"))
                   ?? throw new DomainException($"{r.Number} has no plan '{req.OptionKey ?? "optimal"}'.");
            planAt = r.CompletedAt ?? r.CreatedAt;
            planLabel = $"{r.Number}: {plan.Title}";
        }

        var horizon = req.HorizonDays ?? Math.Min(forecast?.HorizonDays ?? 14, 30);
        var seed = req.Seed ?? RandomNumberGenerator.GetInt32(1, int.MaxValue);
        var sim = new RiskSimulation(tenant.RequireWorkspace(), $"MCS-{await db.RiskSimulations.CountAsync(ct) + 1:0000}", forecast?.Id, req.WarehouseId, horizon,
            req.Trials, seed, req.DemandShockPercent, req.SupplierDelayDays, req.ProposalId, req.OptimizationRunId,
            req.OptimizationRunId is null ? null : req.OptionKey ?? "optimal", planLabel, tenant.UserId ?? throw new ForbiddenException("A signed-in user is required."),
            tenant.ActorName, now);

        // Positions in scope.
        var balances = await db.InventoryBalances.AsNoTracking().Include(b => b.Product)
            .Where(b => req.WarehouseId == null || b.WarehouseId == req.WarehouseId).ToListAsync(ct);
        if (balances.Count == 0) throw new DomainException("There are no stock positions in scope.");
        if ((long)balances.Count * sim.Trials > MaxCells)
            throw new DomainException($"{balances.Count:N0} positions × {sim.Trials:N0} trials is more than this server simulates at once; narrow it to one site or use fewer trials.");
        if ((long)balances.Count * sim.Trials * horizon > RiskSimulation.MaxWork)
            throw new DomainException("This simulation is too large; use fewer trials, a shorter horizon or one site.");
        var codes = await db.Warehouses.AsNoTracking().ToDictionaryAsync(w => w.Id, w => w.Code, ct);
        var positions = balances.Select(b => new Pos
        {
            WarehouseId = b.WarehouseId, ProductId = b.ProductId, Code = codes.GetValueOrDefault(b.WarehouseId, "?"), Sku = b.Product?.Sku ?? "?",
            Available = b.Available, Margin = b.Product is { } p ? Math.Max(0, p.UnitPrice - p.UnitCost) : 0,
        }).ToList();
        var index = positions.Select((p, i) => (p, i)).ToDictionary(x => (x.p.WarehouseId, x.p.ProductId), x => x.i);
        var method = new List<string>();

        // Demand: the forecast's daily point and its interval (as a normal spread), else the recorded average with Poisson-like spread.
        var z = forecast is null ? 1.2816 : NormalQuantile(0.5 + (double)forecast.IntervalLevel / 2);
        var points = forecast is null ? [] : await db.ForecastSeries.AsNoTracking().Where(s => s.RunId == forecast.Id)
            .SelectMany(s => s.Points.Where(p => p.Kind == ForecastPointKind.Forecast).Select(p => new { s.WarehouseId, s.ProductId, p.Day, p.Predicted, p.Lower, p.Upper }))
            .ToListAsync(ct);
        var byPosition = points.GroupBy(p => (p.WarehouseId, p.ProductId)).ToDictionary(g => g.Key, g => g.OrderBy(p => p.Day).ToList());
        int fromForecast = 0, extended = 0;
        foreach (var (b, i) in balances.Select((b, i) => (b, i)))
        {
            var pos = positions[i];
            pos.Mean = new double[horizon];
            pos.Sigma = new double[horizon];
            if (byPosition.TryGetValue((b.WarehouseId, b.ProductId), out var series) && series.Count > 0)
            {
                fromForecast++;
                var tail = series.TakeLast(7).ToList();
                var tailMean = (double)tail.Average(p => p.Predicted);
                var tailSigma = tail.Average(p => Spread(p.Predicted, p.Lower, p.Upper, z));
                var hasExtension = false;
                for (var d = 0; d < horizon; d++)
                {
                    var day = today.AddDays(d);
                    var pt = series.FirstOrDefault(p => p.Day == day);
                    if (pt is not null) { pos.Mean[d] = (double)pt.Predicted; pos.Sigma[d] = Spread(pt.Predicted, pt.Lower, pt.Upper, z); }
                    else { pos.Mean[d] = tailMean; pos.Sigma[d] = tailSigma; hasExtension = true; }
                }
                if (hasExtension) extended++;
                pos.Source = $"Forecast {forecast!.Number} ({series[0].Day:dd MMM}–{series[^1].Day:dd MMM})";
            }
            else
            {
                var mean = (double)b.AverageDailyDemand;
                Array.Fill(pos.Mean, mean);
                Array.Fill(pos.Sigma, Math.Sqrt(Math.Max(0, mean)));
                pos.Source = mean > 0 ? "Recorded average daily demand (no forecast for this position)" : "No recorded demand";
            }
        }
        method.Add(forecast is null
            ? "No completed forecast: demand is each position's recorded average daily demand with Poisson-like spread (σ = √mean)."
            : $"Demand for {fromForecast:N0} of {positions.Count:N0} positions is drawn from {forecast.Number}: each day normal around the point forecast, " +
              $"σ from its {forecast.IntervalLevel:P0} interval (width ÷ {2 * z:0.00}), truncated at zero. Others use their recorded average (σ = √mean).");
        if (extended > 0) method.Add($"{extended:N0} positions run past their forecast's last day; those days repeat the forecast's last-week average and spread.");
        if (sim.DemandShockPercent != 0) method.Add($"Demand shock applied to every draw: {sim.DemandShockPercent:+0;-0}%.");

        // Arrivals already expected, and the delays recorded deliveries actually had.
        var arrivals = new List<Arrival>();
        var orders = await db.SupplierOrders.AsNoTracking().Where(o => o.Status == SupplierOrderStatus.Open)
            .Select(o => new { o.WarehouseId, o.ProductId, o.PromisedArrival, o.Units }).ToListAsync(ct);
        foreach (var o in orders)
            if (index.TryGetValue((o.WarehouseId, o.ProductId), out var i)) arrivals.Add(new(i, DayOf(today, o.PromisedArrival) + sim.SupplierDelayDays, o.Units, true));
        ShipmentStatus[] moving = [ShipmentStatus.Planned, ShipmentStatus.Loading, ShipmentStatus.InTransit, ShipmentStatus.Delayed];
        var lines = await db.Shipments.AsNoTracking().Where(s => moving.Contains(s.Status))
            .SelectMany(s => s.Lines.Select(l => new { s.DestinationWarehouseId, s.OriginWarehouseId, s.Status, l.ProductId, s.Eta, l.Quantity })).ToListAsync(ct);
        foreach (var l in lines)
        {
            if (index.TryGetValue((l.DestinationWarehouseId, l.ProductId), out var i)) arrivals.Add(new(i, DayOf(today, l.Eta), l.Quantity, false));
            // Planned and loading shipments have not left yet: their units are still counted in the source's on-hand stock.
            if (l.Status is ShipmentStatus.Planned or ShipmentStatus.Loading && index.TryGetValue((l.OriginWarehouseId, l.ProductId), out var src))
                arrivals.Add(new(src, 0, -l.Quantity, false));
        }
        foreach (var a in arrivals.Where(a => a.Units > 0)) positions[a.Position].Inbound += a.Units;

        var supplierDelays = await db.SupplierOrders.AsNoTracking().Where(o => o.Status == SupplierOrderStatus.Received && o.ReceivedAt != null)
            .OrderByDescending(o => o.ReceivedAt).Take(500).Select(o => new { o.ReceivedAt, o.PromisedArrival }).ToListAsync(ct);
        var shipDelays = await db.Shipments.AsNoTracking().Where(s => s.Status == ShipmentStatus.Delivered && s.DeliveredAt != null)
            .OrderByDescending(s => s.DeliveredAt).Take(500).Select(s => new { s.DeliveredAt, s.Eta }).ToListAsync(ct);
        var supplierSample = supplierDelays.Select(o => (int)Math.Round((o.ReceivedAt!.Value - o.PromisedArrival).TotalDays)).ToArray();
        var shipSample = shipDelays.Select(s => (int)Math.Round((s.DeliveredAt!.Value - s.Eta).TotalDays)).ToArray();
        method.Add(supplierSample.Length >= MinDelaySamples
            ? $"Supplier arrivals are shifted by a delay drawn from the last {supplierSample.Length} received orders (promised vs received, in days)."
            : $"Supplier arrivals land on their promised day: fewer than {MinDelaySamples} received orders to learn delays from.");
        method.Add(shipSample.Length >= MinDelaySamples
            ? $"Transfer arrivals are shifted by a delay drawn from the last {shipSample.Length} delivered shipments (ETA vs delivered)."
            : $"Transfer arrivals land on their ETA: fewer than {MinDelaySamples} delivered shipments to learn delays from.");
        if (sim.SupplierDelayDays > 0) method.Add($"Scenario: every open supplier order arrives {sim.SupplierDelayDays} day(s) later than promised.");
        if (supplierSample.Length < MinDelaySamples) supplierSample = [];
        if (shipSample.Length < MinDelaySamples) shipSample = [];

        // The plan, as extra stock movements on top of the same draws.
        var planArrivals = new List<Arrival>();
        if (plan is not null)
        {
            var skipped = 0;
            foreach (var m in plan.Moves)
            {
                var transit = Math.Max(1, (int)Math.Ceiling((m.Eta - m.Departure).TotalHours / 24));
                var depart = Math.Max(0, DayOf(planAt, m.Departure) - (today.DayNumber - ForecastService.IstDate(planAt).DayNumber));
                foreach (var l in m.Lines)
                {
                    if (index.TryGetValue((m.FromWarehouseId, l.ProductId), out var src)) planArrivals.Add(new(src, depart, -l.Units, false)); else skipped++;
                    if (index.TryGetValue((m.ToWarehouseId, l.ProductId), out var dst)) planArrivals.Add(new(dst, depart + transit, l.Units, false)); else skipped++;
                }
            }
            foreach (var p in plan.Purchases)
            {
                var lead = Math.Max(1, (int)Math.Ceiling((p.ExpectedArrival - planAt).TotalDays));
                if (index.TryGetValue((p.WarehouseId, p.ProductId), out var dst)) planArrivals.Add(new(dst, lead + sim.SupplierDelayDays, p.Units, true)); else skipped++;
            }
            method.Add($"Plan {planLabel}: transfers leave on day 0 and arrive after their transit time; purchases arrive after their lead time; " +
                       "the same random demand and delays are used with and without it (common random numbers).");
            if (skipped > 0) method.Add($"{skipped} plan line(s) fall outside this simulation's scope and are not modelled.");
        }

        // Simulate.
        var watch = Stopwatch.StartNew();
        var n = positions.Count;
        var t = sim.Trials;
        var asIs = new Accumulator(n, t, horizon);
        var withPlan = plan is null ? null : new Accumulator(n, t, horizon);
        var demand = new double[n][];
        for (var i = 0; i < n; i++) demand[i] = new double[horizon];
        var shock = 1 + (double)sim.DemandShockPercent / 100;
        var baseFlow = new int[n][];
        var planFlow = new int[n][];
        for (var i = 0; i < n; i++) { baseFlow[i] = new int[horizon]; planFlow[i] = new int[horizon]; }

        for (var trial = 0; trial < t; trial++)
        {
            ct.ThrowIfCancellationRequested();
            var rng = new Random(HashCode.Combine(seed, trial));
            for (var i = 0; i < n; i++)
            {
                var pos = positions[i];
                for (var d = 0; d < horizon; d++)
                    demand[i][d] = Math.Max(0, pos.Mean[d] + pos.Sigma[d] * Gaussian(rng)) * shock;
                Array.Clear(baseFlow[i]);
            }
            foreach (var a in arrivals) Place(baseFlow, a, rng, supplierSample, shipSample, horizon);
            asIs.Add(trial, positions, demand, baseFlow);

            if (withPlan is not null)
            {
                var prng = new Random(HashCode.Combine(seed, trial, 7919));
                for (var i = 0; i < n; i++) Array.Copy(baseFlow[i], planFlow[i], horizon);
                foreach (var a in planArrivals) Place(planFlow, a, prng, supplierSample, shipSample, horizon);
                withPlan.Add(trial, positions, demand, planFlow);
            }
        }
        var elapsed = (int)watch.ElapsedMilliseconds;

        // Summaries.
        var rows = Enumerable.Range(0, n).Select(i => new RiskPositionDto(positions[i].WarehouseId, positions[i].Code, positions[i].ProductId, positions[i].Sku,
            positions[i].Available, positions[i].Inbound, Math.Round((decimal)positions[i].Mean.Sum() * (decimal)shock, 1), positions[i].Source,
            asIs.Outcome(i, positions[i].Margin), withPlan?.Outcome(i, positions[i].Margin))).ToList();
        var sites = rows.GroupBy(r => (r.WarehouseId, r.WarehouseCode)).Select(g => new RiskSiteDto(g.Key.WarehouseId, g.Key.WarehouseCode, g.Count(),
            g.Max(r => r.AsIs.StockoutProbability), withPlan is null ? null : g.Max(r => r.WithPlan!.StockoutProbability),
            g.Count(r => r.AsIs.StockoutProbability >= AtRiskThreshold), withPlan is null ? null : g.Count(r => r.WithPlan!.StockoutProbability >= AtRiskThreshold),
            g.Sum(r => r.AsIs.ExpectedLostUnits), withPlan is null ? null : g.Sum(r => r.WithPlan!.ExpectedLostUnits),
            g.Sum(r => r.AsIs.ExpectedLostMargin), withPlan is null ? null : g.Sum(r => r.WithPlan!.ExpectedLostMargin)))
            .OrderByDescending(s => s.MaxStockoutProbability).ThenBy(s => s.WarehouseCode).ToList();
        var curve = Enumerable.Range(0, horizon).Select(d => new RiskDayDto(d, asIs.ShareOutBy(d), withPlan?.ShareOutBy(d))).ToList();
        var top = rows.OrderByDescending(r => Math.Max(r.AsIs.StockoutProbability, r.WithPlan?.StockoutProbability ?? 0))
            .ThenByDescending(r => r.AsIs.ExpectedLostMargin).Take(300).ToList();
        method.Add($"{t:N0} trials, seed {seed}. A position is at risk when it stocks out in at least {AtRiskThreshold:P0} of trials; " +
                   "probabilities carry a 95% Monte Carlo margin (1.96·√(p(1−p)/trials)).");

        var fingerprint = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            horizon, t, seed, sim.DemandShockPercent, sim.SupplierDelayDays, forecast = forecast?.InputFingerprint,
            positions = positions.Select(p => new { p.WarehouseId, p.ProductId, p.Available, p.Mean, p.Sigma }),
            arrivals, planArrivals, supplierSample, shipSample,
        }, Json)));
        sim.Complete(fingerprint, n, sites.Sum(s => s.AtRisk), withPlan is null ? null : sites.Sum(s => s.AtRiskWithPlan ?? 0),
            rows.Sum(r => r.AsIs.ExpectedLostUnits), withPlan is null ? null : rows.Sum(r => r.WithPlan!.ExpectedLostUnits),
            rows.Sum(r => r.AsIs.ExpectedLostMargin), withPlan is null ? null : rows.Sum(r => r.WithPlan!.ExpectedLostMargin), elapsed,
            JsonSerializer.Serialize(method, Json), JsonSerializer.Serialize(new Stored(sites, top, curve, plan?.Moves.ToList() ?? []), Json));
        db.RiskSimulations.Add(sim);
        await Governance.GovernanceService.TouchAsync(db, "monte-carlo-risk", "1", "simulation", "Monte Carlo stock-out simulation",
            "Seeded trials: demand from forecast intervals (truncated normal), arrival delays resampled from recorded deliveries.", clock.UtcNow, ct);
        audit.Record("simulation.montecarlo", "RiskSimulation", sim.Id.ToString(), AuditOutcome.Success,
            after: new { sim.Number, sim.Trials, sim.Seed, sim.HorizonDays, plan = planLabel, sim.InputFingerprint });
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException ex) when (ex is not DbUpdateConcurrencyException)
        {
            throw new ConflictException("Another simulation was recorded at the same moment. Please try again.");
        }
        return await GetAsync(sim.Id, ct);
    }

    private static void Place(int[][] flow, Arrival a, Random rng, int[] supplier, int[] ship, int horizon)
    {
        var sample = a.Supplier ? supplier : ship;
        var delay = a.Units > 0 && sample.Length > 0 ? sample[rng.Next(sample.Length)] : 0;
        var day = Math.Max(0, a.Day + delay);
        if (day < horizon) flow[a.Position][day] += a.Units;
    }

    /// <summary>Per-trial outcomes for every position, kept for probabilities and quantiles.</summary>
    private sealed class Accumulator(int n, int trials, int horizon)
    {
        private readonly float[] _lost = new float[n * trials];
        private readonly float[] _end = new float[n * trials];
        private readonly short[] _out = new short[n * trials]; // first stock-out day, −1 for none
        private readonly long[] _outBy = new long[horizon];

        public void Add(int trial, List<Pos> positions, double[][] demand, int[][] flow)
        {
            for (var i = 0; i < positions.Count; i++)
            {
                double stock = positions[i].Available, lost = 0;
                short first = -1;
                for (var d = 0; d < demand[i].Length; d++)
                {
                    stock = Math.Max(0, stock + flow[i][d]);
                    var served = Math.Min(stock, demand[i][d]);
                    lost += demand[i][d] - served;
                    stock -= served;
                    if (first < 0 && demand[i][d] - served > 0.5) first = (short)d;
                }
                var k = i * trials + trial;
                _lost[k] = (float)lost;
                _end[k] = (float)stock;
                _out[k] = first;
                if (first >= 0) _outBy[first]++;
            }
        }

        public RiskOutcomeDto Outcome(int i, decimal margin)
        {
            var lost = new float[trials];
            var end = new float[trials];
            Array.Copy(_lost, i * trials, lost, 0, trials);
            Array.Copy(_end, i * trials, end, 0, trials);
            var days = new List<short>();
            for (var k = 0; k < trials; k++) if (_out[i * trials + k] >= 0) days.Add(_out[i * trials + k]);
            Array.Sort(lost);
            Array.Sort(end);
            days.Sort();
            var p = (double)days.Count / trials;
            var mean = lost.Average();
            return new RiskOutcomeDto(Math.Round((decimal)p, 4), Math.Round((decimal)(1.96 * Math.Sqrt(p * (1 - p) / trials)), 4), Math.Round((decimal)mean, 1),
                Math.Round((decimal)Q(lost, 0.9), 1), Math.Round((decimal)mean * margin, 2), days.Count * 2 >= trials ? days[days.Count / 2] : null,
                Math.Round((decimal)Q(end, 0.1), 1), Math.Round((decimal)Q(end, 0.5), 1), Math.Round((decimal)Q(end, 0.9), 1));
        }

        /// <summary>Expected share of positions that have stocked out by the end of day d.</summary>
        public decimal ShareOutBy(int d)
        {
            long cum = 0;
            for (var k = 0; k <= d; k++) cum += _outBy[k];
            return Math.Round((decimal)cum / ((long)n * trials), 4);
        }

        private static float Q(float[] sorted, double q) => sorted[Math.Min(sorted.Length - 1, (int)Math.Floor(q * sorted.Length))];
    }

    // ── Queries ──────────────────────────────────────────────────────────────────────────────────────────

    public async Task<PagedResult<RiskSimulationSummaryDto>> ListAsync(int? page, int? pageSize, CancellationToken ct)
    {
        var q = new PageQuery(page ?? 1, pageSize ?? 20);
        var total = await db.RiskSimulations.CountAsync(ct);
        var rows = await db.RiskSimulations.AsNoTracking().OrderByDescending(r => r.CreatedAt).Skip((q.SafePage - 1) * q.SafePageSize).Take(q.SafePageSize)
            .ToListAsync(ct);
        return new PagedResult<RiskSimulationSummaryDto>(rows.Select(Summary).ToList(), q.SafePage, q.SafePageSize, total);
    }

    public async Task<RiskSimulationDto> GetAsync(Guid id, CancellationToken ct)
    {
        var s = await db.RiskSimulations.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException("Simulation not found.");
        var stored = JsonSerializer.Deserialize<Stored>(s.ResultJson, Json) ?? new Stored([], [], [], []);
        var forecastNumber = s.ForecastRunId is { } f ? await db.ForecastRuns.AsNoTracking().Where(r => r.Id == f).Select(r => r.Number).FirstOrDefaultAsync(ct) : null;
        return new RiskSimulationDto(Summary(s), s.ForecastRunId, forecastNumber, s.WarehouseId, s.Seed, s.DemandShockPercent, s.SupplierDelayDays, s.ProposalId,
            s.OptimizationRunId, s.OptionKey, s.InputFingerprint, s.ElapsedMs, JsonSerializer.Deserialize<List<string>>(s.MethodJson, Json) ?? [],
            stored.Sites, stored.Positions, stored.Curve, stored.PlanMoves);
    }

    private static RiskSimulationSummaryDto Summary(RiskSimulation s) => new(s.Id, s.Number, s.HorizonDays, s.Trials, s.PlanLabel, s.Positions, s.AtRisk,
        s.AtRiskWithPlan, s.ExpectedLostUnits, s.ExpectedLostUnitsWithPlan, s.ExpectedLostMargin, s.ExpectedLostMarginWithPlan, s.RequestedByName, s.CreatedAt);

    // ── Maths ────────────────────────────────────────────────────────────────────────────────────────────

    private static int DayOf(DateOnly today, DateTimeOffset at) => ForecastService.IstDate(at).DayNumber - today.DayNumber;
    private static int DayOf(DateTimeOffset from, DateTimeOffset at) => Math.Max(0, (int)Math.Floor((at - from).TotalDays));

    private static double Spread(decimal point, decimal? lower, decimal? upper, double z) =>
        lower is { } l && upper is { } u && u > l ? (double)(u - l) / (2 * z) : Math.Sqrt(Math.Max(0, (double)point));

    private static double Gaussian(Random rng)
    {
        var u1 = 1.0 - rng.NextDouble();
        var u2 = rng.NextDouble();
        return Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
    }

    /// <summary>Inverse standard normal CDF (Acklam's rational approximation, relative error &lt; 1.2e-9).</summary>
    public static double NormalQuantile(double p)
    {
        if (p is <= 0 or >= 1) throw new ArgumentOutOfRangeException(nameof(p));
        double[] a = [-3.969683028665376e+01, 2.209460984245205e+02, -2.759285104469687e+02, 1.383577518672690e+02, -3.066479806614716e+01, 2.506628277459239e+00];
        double[] b = [-5.447609879822406e+01, 1.615858368580409e+02, -1.556989798598866e+02, 6.680131188771972e+01, -1.328068155288572e+01];
        double[] c = [-7.784894002430293e-03, -3.223964580411365e-01, -2.400758277161838e+00, -2.549732539343734e+00, 4.374664141464968e+00, 2.938163982698783e+00];
        double[] d = [7.784695709041462e-03, 3.224671290700398e-01, 2.445134137142996e+00, 3.754408661907416e+00];
        const double low = 0.02425;
        if (p < low)
        {
            var q = Math.Sqrt(-2 * Math.Log(p));
            return (((((c[0] * q + c[1]) * q + c[2]) * q + c[3]) * q + c[4]) * q + c[5]) / ((((d[0] * q + d[1]) * q + d[2]) * q + d[3]) * q + 1);
        }
        if (p > 1 - low)
        {
            var q = Math.Sqrt(-2 * Math.Log(1 - p));
            return -(((((c[0] * q + c[1]) * q + c[2]) * q + c[3]) * q + c[4]) * q + c[5]) / ((((d[0] * q + d[1]) * q + d[2]) * q + d[3]) * q + 1);
        }
        var r = p - 0.5;
        var s2 = r * r;
        return (((((a[0] * s2 + a[1]) * s2 + a[2]) * s2 + a[3]) * s2 + a[4]) * s2 + a[5]) * r / (((((b[0] * s2 + b[1]) * s2 + b[2]) * s2 + b[3]) * s2 + b[4]) * s2 + 1);
    }
}
