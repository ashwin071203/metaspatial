using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Metaspatial.Application.Abstractions;
using Metaspatial.Application.Access;
using Metaspatial.Contracts;
using Metaspatial.Contracts.Intelligence;
using Metaspatial.Domain.Audit;
using Metaspatial.Domain.Common;
using Metaspatial.Domain.Governance;
using Metaspatial.Domain.Intelligence;
using Metaspatial.Domain.Inventory;
using Metaspatial.Domain.Logistics;
using Metaspatial.Domain.Procurement;
using Metaspatial.Domain.Simulation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Metaspatial.Application.Intelligence;

/// <summary>Queues work for the in-process intelligence runner (API host).</summary>
public interface IIntelligenceQueue
{
    ValueTask EnqueueForecastAsync(Guid workspaceId, Guid runId, CancellationToken ct);
}

/// <summary>
/// Demand forecasting from recorded sales. A run is queued by a user, executed in the background (it can take a while for many
/// positions), and stored in full: inputs, model versions, backtest accuracy per model, daily predictions with intervals,
/// feature attributions and the stock-out risk and replenishment quantity each forecast implies.
/// </summary>
public sealed class ForecastService(IAppDbContext db, ITenantContext tenant, IMlService ml, IIntelligenceQueue queue, IAuditLog audit,
    WorkspaceClock clock, ILogger<ForecastService> log)
{
    public const int MaxPositions = 2000;
    public const int MaxHistoryDays = 730;
    public const int ReviewPeriodDays = 7;
    public const int DefaultLeadTimeDays = 7;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static readonly Dictionary<string, string> FeatureDescriptions = new()
    {
        ["lag_1"] = "Units sold the previous day",
        ["lag_7"] = "Units sold on the same weekday last week",
        ["lag_14"] = "Units sold on the same weekday two weeks ago",
        ["lag_28"] = "Units sold on the same weekday four weeks ago",
        ["mean_7"] = "Average daily units over the previous 7 days",
        ["mean_28"] = "Average daily units over the previous 28 days",
        ["std_28"] = "Day-to-day variation over the previous 28 days",
        ["day_of_week"] = "Day of the week",
        ["day_of_month"] = "Day of the month",
        ["month"] = "Month of the year",
    };

    // ── Commands ──────────────────────────────────────────────────────────────────────────────────────────

    public async Task<ForecastRunDto> CreateAsync(CreateForecastRequest req, CancellationToken ct)
    {
        if (!ml.Enabled) throw new MlUnavailableException("The ML service is not configured, so forecasts cannot run. Everything else keeps working.");
        if (req.Model is { } m && m.Length > 32) throw new DomainException("Unknown model.");
        var positions = await ScopeQuery(req.WarehouseId, req.Category, req.ProductId).CountAsync(ct);
        if (positions == 0) throw new DomainException("No stock positions match this scope. Add products and record stock or sales first.");
        if (positions > MaxPositions)
            throw new DomainException($"{positions:N0} positions match; a run is limited to {MaxPositions:N0}. Narrow it by site or category.");

        var time = await clock.GetAsync(ct);
        var number = $"FCR-{await db.ForecastRuns.CountAsync(ct) + 1:0000}";
        var run = new ForecastRun(tenant.RequireWorkspace(), number, req.HorizonDays, req.IntervalLevel, req.WarehouseId, req.Category, req.ProductId,
            req.Model, tenant.UserId ?? throw new ForbiddenException("A signed-in user is required."), tenant.ActorName, time.Now);
        db.ForecastRuns.Add(run);
        audit.Record("forecast.queue", "ForecastRun", run.Id.ToString(), AuditOutcome.Success,
            after: new { run.Number, run.HorizonDays, req.WarehouseId, req.Category, req.ProductId, model = req.Model, positions });
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException ex) when (ex is not DbUpdateConcurrencyException)
        {
            throw new ConflictException("Another forecast was queued at the same moment. Please try again.");
        }
        await queue.EnqueueForecastAsync(run.WorkspaceId, run.Id, ct);
        return await GetAsync(run.Id, ct);
    }

    /// <summary>Runs a queued forecast. Requires a system tenant context for the run's workspace. Failures are recorded on the run, never dropped.</summary>
    public async Task ExecuteAsync(Guid runId, CancellationToken ct)
    {
        var run = await db.ForecastRuns.SingleOrDefaultAsync(r => r.Id == runId, ct);
        if (run is null || run.Status != RunStatus.Queued) return;
        var time = await clock.GetAsync(ct);
        run.Start(time.Now);
        await db.SaveChangesAsync(ct);

        try
        {
            await RunAsync(run, time.Now, ct);
            audit.Record("forecast.run", "ForecastRun", run.Id.ToString(), AuditOutcome.Success,
                after: new { run.Number, run.PositionsForecast, run.PositionsSkipped, run.ModelVersion, run.InputFingerprint });
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            var message = ex switch
            {
                MlUnavailableException u => u.Message,
                MlRejectedException r => "The model service rejected the input: " + string.Join("; ", r.Problems),
                DomainException d => d.Message,
                _ => "Unexpected error while forecasting. The details are in the server log.",
            };
            if (ex is not (MlUnavailableException or MlRejectedException or DomainException)) log.LogError(ex, "Forecast run {Run} failed", run.Number);
            else log.LogWarning("Forecast run {Run} failed: {Message}", run.Number, message);
            db.ChangeTracker.Clear();
            run = await db.ForecastRuns.SingleAsync(r => r.Id == runId, ct);
            run.Fail(clock.UtcNow, message);
            audit.Record("forecast.run", "ForecastRun", run.Id.ToString(), AuditOutcome.Failed, detail: message, after: new { run.Number });
        }
        await db.SaveChangesAsync(ct);
    }

    private async Task RunAsync(ForecastRun run, DateTimeOffset now, CancellationToken ct)
    {
        var today = IstDate(now);
        var historyEnd = today.AddDays(-1); // today's sales are partial, so the history ends yesterday
        var earliest = today.AddDays(-MaxHistoryDays);

        var balances = await ScopeQuery(run.WarehouseId, run.Category, run.ProductId).Include(b => b.Product).AsNoTracking().ToListAsync(ct);
        var warehouses = await db.Warehouses.AsNoTracking().ToDictionaryAsync(w => w.Id, w => w.Code, ct);
        var siteIds = balances.Select(b => b.WarehouseId).Distinct().ToList();
        var productIds = balances.Select(b => b.ProductId).Distinct().ToList();
        var startUtc = IstStartUtc(earliest);
        var endUtc = IstStartUtc(today);

        // Every movement dates the start of a position's record: before its first movement, a zero would mean "unknown", not "no sales".
        var firsts = await db.StockMovements.AsNoTracking()
            .Where(x => siteIds.Contains(x.WarehouseId) && productIds.Contains(x.ProductId))
            .GroupBy(x => new { x.WarehouseId, x.ProductId }).Select(g => new { g.Key.WarehouseId, g.Key.ProductId, First = g.Min(x => x.OccurredAt) })
            .ToDictionaryAsync(x => (x.WarehouseId, x.ProductId), x => x.First, ct);
        var sales = await db.StockMovements.AsNoTracking()
            .Where(x => x.Kind == StockMovementKind.Sale && x.OccurredAt >= startUtc && x.OccurredAt < endUtc
                        && siteIds.Contains(x.WarehouseId) && productIds.Contains(x.ProductId))
            .Select(x => new { x.WarehouseId, x.ProductId, x.OccurredAt, x.Quantity }).ToListAsync(ct);
        var daily = sales.GroupBy(x => (x.WarehouseId, x.ProductId))
            .ToDictionary(g => g.Key, g => g.GroupBy(x => IstDate(x.OccurredAt)).ToDictionary(d => d.Key, d => (double)d.Sum(x => x.Quantity)));

        var series = new List<MlSeries>();
        var skipped = new List<SkippedPositionDto>();
        var byId = new Dictionary<string, InventoryBalance>();
        DateOnly? from = null;
        foreach (var b in balances.OrderBy(b => b.Id))
        {
            if (!firsts.TryGetValue((b.WarehouseId, b.ProductId), out var first) || IstDate(first) > historyEnd)
            {
                skipped.Add(new(b.WarehouseId, warehouses.GetValueOrDefault(b.WarehouseId, "?"), b.ProductId, b.Product!.Sku, 0,
                    "No recorded history before today. Record or import sales to forecast this position."));
                continue;
            }
            var start = IstDate(first) < earliest ? earliest : IstDate(first);
            var days = historyEnd.DayNumber - start.DayNumber + 1;
            var perDay = daily.GetValueOrDefault((b.WarehouseId, b.ProductId)) ?? [];
            var values = Enumerable.Range(0, days).Select(i => perDay.GetValueOrDefault(start.AddDays(i))).ToList();
            var id = b.Id.ToString("N");
            byId[id] = b;
            series.Add(new MlSeries(id, start.ToString("yyyy-MM-dd"), values));
            if (from is null || start < from) from = start;
        }

        var fingerprint = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { run.HorizonDays, series }, Json)));
        run.SetInput(today, from, series.Count > 0 ? historyEnd : null, fingerprint, balances.Count);
        if (series.Count == 0)
        {
            run.Complete(clock.UtcNow, "n/a", "n/a", null, null, "No position has recorded history yet.", 0, "[]",
                JsonSerializer.Serialize(skipped, Json), skipped.Count);
            return;
        }

        var models = run.ForcedModel is null ? null : (IReadOnlyList<string>)[run.ForcedModel];
        var result = await ml.ForecastAsync(new MlForecastRequest(run.HorizonDays, (double)run.IntervalLevel, models, run.ForcedModel, Explain: true, series), ct);

        foreach (var x in result.Insufficient)
        {
            var b = byId[x.Id];
            skipped.Add(new(b.WarehouseId, warehouses.GetValueOrDefault(b.WarehouseId, "?"), b.ProductId, b.Product!.Sku, x.Days, x.Reason));
        }

        var arrivals = await InboundAsync(db, siteIds, productIds, today, ct);
        var leadTimes = await LeadTimesAsync(db, ct);
        foreach (var f in result.Series)
        {
            var b = byId[f.Id];
            var s = new ForecastSeries(run.WorkspaceId, run.Id, b.WarehouseId, b.ProductId, f.Model, f.ModelLabel, f.SelectionReason, f.HistoryDays,
                D(f.HistoryUnits), f.WeeklyPattern.Detected, f.WeeklyPattern.Acf7 is { } a ? D(a) : null, f.IntervalNote,
                JsonSerializer.Serialize(f.UnusualDays, Json));
            foreach (var (key, score) in f.Evaluation)
                s.Evaluations.Add(new ForecastEvaluation(s.Id, key, D(score.Mae), D(score.Rmse), N(score.Wape), N(score.Mase), D(score.Bias), score.Points,
                    score.Folds, D(score.AbsError), D(score.AbsActual), key == f.Model));
            for (var i = 0; i < f.Point.Count; i++)
                s.Points.Add(new ForecastPoint(s.Id, ForecastPointKind.Forecast, today.AddDays(i), D(f.Point[i]), f.Lower is null ? null : D(f.Lower[i]),
                    f.Upper is null ? null : D(f.Upper[i]), null));
            if (f.BacktestActuals is { } bt)
            {
                var first = DateOnly.Parse(bt.FirstDay);
                for (var i = 0; i < bt.Actual.Count; i++)
                    s.Points.Add(new ForecastPoint(s.Id, ForecastPointKind.Backtest, first.AddDays(i), D(bt.Predicted[i]), null, null, D(bt.Actual[i])));
            }
            if (f.Attribution is { } attr)
                foreach (var feat in attr.Features)
                    s.Attributions.Add(new FeatureAttribution(s.Id, feat.Name, D(feat.MeanAbsContribution), D(feat.MeanContribution),
                        feat.MeanValue is { } mv ? D(mv) : null, attr.Method, D(attr.BaseValue)));

            ApplyRisk(s, b, f, arrivals.GetValueOrDefault((b.WarehouseId, b.ProductId)) ?? [], leadTimes.GetValueOrDefault(b.Product!.Category));
            run.Series.Add(s);
        }

        await RegisterModelsAsync(result, run.ForcedModel, ct);
        run.Complete(clock.UtcNow, result.ModelVersion, (await ml.InfoAsync(ct)).ServiceVersion, result.Backtest.TestDays, result.Backtest.Folds,
            result.Backtest.Note, result.ElapsedMs, JsonSerializer.Serialize(result.Models.Select(m => new ModelNoteDto(m.Key, m.Label, m.Note)), Json),
            JsonSerializer.Serialize(skipped, Json), skipped.Count);
    }

    /// <summary>
    /// Stock-out day: the first forecast day on which projected stock (available + scheduled arrivals − cumulative forecast) falls
    /// below zero. Recommended order: forecast demand over lead time + one review period, plus safety stock, less available stock
    /// and arrivals due within that window. Both are computed again at the interval's upper bound as a pessimistic case.
    /// </summary>
    private static void ApplyRisk(ForecastSeries s, InventoryBalance b, MlSeriesForecast f, Dictionary<int, int> arrivals, int? leadTime)
    {
        int? StockoutDay(IReadOnlyList<double> demand)
        {
            double stock = b.Available;
            for (var d = 0; d < demand.Count; d++)
            {
                stock += arrivals.GetValueOrDefault(d) - demand[d];
                if (stock < 0) return d;
            }
            return null;
        }

        var lead = leadTime ?? DefaultLeadTimeDays;
        var window = lead + ReviewPeriodDays;
        double Demand(IReadOnlyList<double> p) => window <= p.Count ? p.Take(window).Sum() : p.Sum() + p.Average() * (window - p.Count);
        var inboundInWindow = arrivals.Where(kv => kv.Key < window).Sum(kv => kv.Value);
        var need = Demand(f.Point) + b.SafetyStock - b.Available - inboundInWindow;
        var basis = $"Forecast demand over {lead} day{(lead == 1 ? "" : "s")} of lead time" + (leadTime is null ? " (assumed: no supplier carries this category)" : "") +
                    $" + a {ReviewPeriodDays}-day review period, plus safety stock ({b.SafetyStock:N0}), less available stock ({b.Available:N0}) and arrivals due in that window ({inboundInWindow:N0})." +
                    (window > f.Point.Count ? $" Days beyond the {f.Point.Count}-day horizon use the forecast's daily average." : "");

        s.SetRisk(b.Available, arrivals.Values.Sum(), b.SafetyStock, D(f.Point.Sum()), f.Upper is null ? null : D(f.Upper.Sum()), StockoutDay(f.Point),
            f.Upper is null ? null : StockoutDay(f.Upper), (int)Math.Max(0, Math.Ceiling(need)), lead, basis);
    }

    /// <summary>Units arriving per (site, product) by day offset from today: open purchase orders by promised date, shipments by ETA.</summary>
    internal static async Task<Dictionary<(Guid, Guid), Dictionary<int, int>>> InboundAsync(IAppDbContext db, List<Guid> sites, List<Guid> products, DateOnly today,
        CancellationToken ct)
    {
        var result = new Dictionary<(Guid, Guid), Dictionary<int, int>>();
        void Add(Guid site, Guid product, DateTimeOffset at, int units)
        {
            var day = Math.Max(0, IstDate(at).DayNumber - today.DayNumber);
            if (!result.TryGetValue((site, product), out var map)) result[(site, product)] = map = [];
            map[day] = map.GetValueOrDefault(day) + units;
        }
        var orders = await db.SupplierOrders.AsNoTracking()
            .Where(o => o.Status == SupplierOrderStatus.Open && sites.Contains(o.WarehouseId) && products.Contains(o.ProductId))
            .Select(o => new { o.WarehouseId, o.ProductId, o.PromisedArrival, o.Units }).ToListAsync(ct);
        foreach (var o in orders) Add(o.WarehouseId, o.ProductId, o.PromisedArrival, o.Units);
        ShipmentStatus[] moving = [ShipmentStatus.Planned, ShipmentStatus.Loading, ShipmentStatus.InTransit, ShipmentStatus.Delayed];
        var lines = await db.Shipments.AsNoTracking().Where(s => moving.Contains(s.Status) && sites.Contains(s.DestinationWarehouseId))
            .SelectMany(s => s.Lines.Select(l => new { s.DestinationWarehouseId, l.ProductId, s.Eta, l.Quantity })).ToListAsync(ct);
        foreach (var l in lines.Where(l => products.Contains(l.ProductId))) Add(l.DestinationWarehouseId, l.ProductId, l.Eta, l.Quantity);
        return result;
    }

    /// <summary>Shortest supplier lead time per category, from the workspace's suppliers.</summary>
    internal static async Task<Dictionary<string, int>> LeadTimesAsync(IAppDbContext db, CancellationToken ct)
    {
        var suppliers = await db.Suppliers.AsNoTracking().Select(s => new { s.Categories, s.LeadTimeDays }).ToListAsync(ct);
        return suppliers.SelectMany(s => s.Categories.Select(c => (c, s.LeadTimeDays)))
            .GroupBy(x => x.c, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Min(x => x.LeadTimeDays), StringComparer.OrdinalIgnoreCase);
    }

    private async Task RegisterModelsAsync(MlForecastResponse result, string? forced, CancellationToken ct)
    {
        var now = clock.UtcNow;
        foreach (var m in result.Models.Where(m => m.Note is null || forced is not null))
        {
            var key = $"forecast.{m.Key}";
            var existing = await db.ModelVersions.SingleOrDefaultAsync(x => x.Key == key && x.Version == result.ModelVersion, ct);
            if (existing is null)
                db.ModelVersions.Add(new ModelVersion(key, result.ModelVersion, "forecast", m.Label, ModelDescription(m.Key), now));
            else existing.Touch(now);
        }
    }

    public static string ModelDescription(string key) => key switch
    {
        "seasonal_naive" => "Repeats the last observed week. The standard weekly baseline.",
        "moving_average" => "Flat trailing 28-day average: the method METASPATIAL used before machine-learned forecasts (ADR 40).",
        "weekday_profile" => "Trailing 28-day level multiplied by a day-of-week index estimated from up to 16 weeks.",
        "gradient_boosting" => "scikit-learn histogram gradient boosting, trained across all positions in the run on level-scaled history; recursive multi-day forecasts.",
        "xgboost" => "XGBoost gradient-boosted trees, trained across all positions in the run on level-scaled history; recursive multi-day forecasts; exact TreeSHAP attributions.",
        _ => key,
    };

    /// <summary>
    /// After a restart: queued runs are returned for re-queueing; runs that were mid-flight are failed with the reason, because
    /// their in-memory work is gone. Runs across all workspaces (system context).
    /// </summary>
    public static async Task<IReadOnlyList<(Guid WorkspaceId, Guid RunId)>> RecoverAsync(IAppDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        var open = await db.ForecastRuns.IgnoreQueryFilters().Where(r => r.Status == RunStatus.Queued || r.Status == RunStatus.Running)
            .OrderBy(r => r.CreatedAt).ToListAsync(ct);
        foreach (var r in open.Where(r => r.Status == RunStatus.Running))
            r.Fail(now, "Interrupted by a platform restart. Run the forecast again.");
        await db.SaveChangesAsync(ct);
        return open.Where(r => r.Status == RunStatus.Queued).Select(r => (r.WorkspaceId, r.Id)).ToList();
    }

    // ── Queries ───────────────────────────────────────────────────────────────────────────────────────────

    public async Task<PagedResult<ForecastRunSummaryDto>> ListAsync(int? page, int? pageSize, CancellationToken ct)
    {
        var q = new PageQuery(page ?? 1, pageSize ?? 20);
        var total = await db.ForecastRuns.CountAsync(ct);
        var runs = await db.ForecastRuns.AsNoTracking().OrderByDescending(r => r.CreatedAt).Skip((q.SafePage - 1) * q.SafePageSize).Take(q.SafePageSize).ToListAsync(ct);
        var ids = runs.Select(r => r.Id).ToList();
        var risk = await db.ForecastSeries.AsNoTracking().Where(s => ids.Contains(s.RunId) && s.StockoutDay != null)
            .GroupBy(s => s.RunId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        var scopes = await ScopeLabelsAsync(runs, ct);
        return new PagedResult<ForecastRunSummaryDto>(runs.Select(r => Summary(r, risk.GetValueOrDefault(r.Id), scopes[r.Id])).ToList(),
            q.SafePage, q.SafePageSize, total);
    }

    public async Task<ForecastRunDto> GetAsync(Guid id, CancellationToken ct)
    {
        var run = await db.ForecastRuns.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException("Forecast run not found.");
        var rows = await RowsAsync(run.Id, null, ct);
        var scope = (await ScopeLabelsAsync([run], ct))[run.Id];
        return new ForecastRunDto(Summary(run, rows.Count(r => r.StockoutDay is not null), scope), run.FirstForecastDay, run.HistoryFrom, run.HistoryTo,
            run.InputFingerprint, run.ModelVersion, run.ServiceVersion, run.IntervalLevel, run.BacktestTestDays, run.BacktestFolds, run.BacktestNote,
            run.ElapsedMs, JsonSerializer.Deserialize<List<ModelNoteDto>>(run.ModelNotesJson, Json) ?? [],
            JsonSerializer.Deserialize<List<SkippedPositionDto>>(run.SkippedJson, Json) ?? [], rows, Method(run));
    }

    public async Task<ForecastSeriesDetailDto> GetSeriesAsync(Guid runId, Guid seriesId, CancellationToken ct)
    {
        var s = await db.ForecastSeries.AsNoTracking().Include(x => x.Evaluations).Include(x => x.Points).Include(x => x.Attributions)
                    .SingleOrDefaultAsync(x => x.Id == seriesId && x.RunId == runId, ct) ?? throw new NotFoundException("Forecast not found.");
        var run = await db.ForecastRuns.AsNoTracking().SingleAsync(r => r.Id == runId, ct);
        var row = (await RowsAsync(runId, seriesId, ct)).Single();

        // Recorded sales for the last 56 days of history, for the actual-vs-forecast chart.
        var history = new List<ActualDto>();
        if (run.HistoryTo is { } to)
        {
            var from = to.AddDays(-55);
            var sales = await db.StockMovements.AsNoTracking()
                .Where(m => m.Kind == StockMovementKind.Sale && m.WarehouseId == s.WarehouseId && m.ProductId == s.ProductId
                            && m.OccurredAt >= IstStartUtc(from) && m.OccurredAt < IstStartUtc(to.AddDays(1)))
                .Select(m => new { m.OccurredAt, m.Quantity }).ToListAsync(ct);
            var perDay = sales.GroupBy(x => IstDate(x.OccurredAt)).ToDictionary(g => g.Key, g => g.Sum(x => x.Quantity));
            var start = run.HistoryFrom is { } hf && hf > from ? hf : from;
            for (var d = start; d <= to; d = d.AddDays(1)) history.Add(new ActualDto(d, perDay.GetValueOrDefault(d)));
        }

        var labels = await db.ModelVersions.AsNoTracking().Where(m => m.Kind == "forecast").Select(m => new { m.Key, m.Label }).ToListAsync(ct);
        string Label(string key) => labels.FirstOrDefault(l => l.Key == $"forecast.{key}")?.Label ?? key;
        var attr = s.Attributions.OrderByDescending(a => a.MeanAbsContribution).ToList();
        return new ForecastSeriesDetailDto(row, s.SelectionReason, s.IntervalNote, s.WeeklyAcf, history,
            s.Points.Where(p => p.Kind == ForecastPointKind.Forecast).OrderBy(p => p.Day).Select(ToDto).ToList(),
            s.Points.Where(p => p.Kind == ForecastPointKind.Backtest).OrderBy(p => p.Day).Select(ToDto).ToList(),
            s.Evaluations.OrderBy(e => e.Wape ?? decimal.MaxValue).ThenBy(e => e.Mae)
                .Select(e => new ModelScoreDto(e.ModelKey, Label(e.ModelKey), e.Mae, e.Rmse, e.Wape, e.Mase, e.Bias, e.Points, e.Folds, e.Selected)).ToList(),
            attr.FirstOrDefault()?.Method, attr.FirstOrDefault()?.BaseValue,
            attr.Select(a => new AttributionDto(a.Feature, FeatureDescriptions.GetValueOrDefault(a.Feature, a.Feature), a.MeanAbsContribution, a.MeanContribution, a.MeanValue)).ToList(),
            (JsonSerializer.Deserialize<List<MlUnusualDay>>(s.UnusualDaysJson, Json) ?? [])
                .Select(u => new UnusualDayDto(DateOnly.Parse(u.Date), D(u.Units), D(u.RobustZ))).ToList(),
            s.ReplenishmentBasis, s.LeadTimeDays);
    }

    /// <summary>Model comparison over the positions where every model was backtested, so each model is judged on the same days.</summary>
    public async Task<ForecastEvaluationDto> EvaluationAsync(Guid runId, CancellationToken ct)
    {
        var run = await db.ForecastRuns.AsNoTracking().SingleOrDefaultAsync(r => r.Id == runId, ct) ?? throw new NotFoundException("Forecast run not found.");
        var evals = await db.ForecastSeries.AsNoTracking().Where(s => s.RunId == runId).SelectMany(s => s.Evaluations).ToListAsync(ct);
        var models = evals.Select(e => e.ModelKey).Distinct().ToList();
        var common = evals.GroupBy(e => e.SeriesId).Where(g => g.Select(e => e.ModelKey).Distinct().Count() == models.Count).Select(g => g.Key).ToHashSet();
        var labels = await db.ModelVersions.AsNoTracking().Where(m => m.Kind == "forecast").ToDictionaryAsync(m => m.Key + "@" + m.Version, m => m.Label, ct);
        var rows = models.Select(m =>
        {
            var set = evals.Where(e => e.ModelKey == m && common.Contains(e.SeriesId)).ToList();
            var points = set.Sum(e => e.Points);
            var absActual = set.Sum(e => e.SumAbsActual);
            var mases = set.Where(e => e.Mase is not null).Select(e => e.Mase!.Value).ToList();
            return new ModelComparisonDto(m, labels.GetValueOrDefault($"forecast.{m}@{run.ModelVersion}", m), set.Count,
                absActual > 0 ? Math.Round(set.Sum(e => e.SumAbsError) / absActual, 4) : null,
                points > 0 ? Math.Round(set.Sum(e => e.SumAbsError) / points, 4) : 0,
                points > 0 ? Math.Round((decimal)Math.Sqrt((double)(set.Sum(e => e.Rmse * e.Rmse * e.Points) / points)), 4) : 0,
                mases.Count > 0 ? Math.Round(mases.Average(), 4) : null,
                points > 0 ? Math.Round(set.Sum(e => e.Bias * e.Points) / points, 4) : 0,
                evals.Count(e => e.ModelKey == m && e.Selected));
        }).OrderBy(r => r.Wape ?? decimal.MaxValue).ToList();
        return new ForecastEvaluationDto(run.Id, run.Number, common.Count, run.BacktestTestDays, run.BacktestFolds, run.BacktestNote, rows,
        [
            "Rolling-origin backtest: each model is refitted on history up to an origin and forecasts the following days, which it never saw. Up to three non-overlapping windows, newest first.",
            "WAPE = Σ|forecast − actual| ÷ Σ actual, pooled over all compared positions and days. Lower is better; it stays defined when some days have zero sales.",
            "MAE = mean absolute error in units per day. RMSE penalises large misses more. Bias > 0 means the model over-forecasts on average.",
            "MASE = MAE ÷ the in-sample error of repeating last week (below 1 beats that naive rule). Undefined for a position with no week-to-week variation.",
            "MAPE is not reported: it divides by each day's sales and is meaningless on days with zero or very small sales.",
        ]);
    }

    // ── Helpers ───────────────────────────────────────────────────────────────────────────────────────────

    private IQueryable<InventoryBalance> ScopeQuery(Guid? warehouseId, string? category, Guid? productId)
    {
        var q = db.InventoryBalances.AsQueryable();
        if (warehouseId is { } w) q = q.Where(b => b.WarehouseId == w);
        if (productId is { } p) q = q.Where(b => b.ProductId == p);
        if (!string.IsNullOrWhiteSpace(category)) q = q.Where(b => b.Product!.Category == category);
        return q;
    }

    private async Task<List<ForecastSeriesRowDto>> RowsAsync(Guid runId, Guid? seriesId, CancellationToken ct)
    {
        var q = db.ForecastSeries.AsNoTracking().Where(s => s.RunId == runId);
        if (seriesId is { } sid) q = q.Where(s => s.Id == sid);
        var rows = await q.Select(s => new
        {
            S = s,
            Wape = s.Evaluations.Where(e => e.Selected).Select(e => e.Wape).FirstOrDefault(),
            MaWape = s.Evaluations.Where(e => e.ModelKey == "moving_average").Select(e => e.Wape).FirstOrDefault(),
        }).ToListAsync(ct);
        var warehouses = await db.Warehouses.AsNoTracking().ToDictionaryAsync(w => w.Id, w => w.Code, ct);
        var pids = rows.Select(r => r.S.ProductId).Distinct().ToList();
        var products = await db.Products.AsNoTracking().Where(p => pids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
        return rows.Select(r =>
        {
            var s = r.S;
            var p = products[s.ProductId];
            var unusual = JsonSerializer.Deserialize<List<JsonElement>>(s.UnusualDaysJson, Json)?.Count ?? 0;
            return new ForecastSeriesRowDto(s.Id, s.WarehouseId, warehouses.GetValueOrDefault(s.WarehouseId, "?"), s.ProductId, p.Sku, p.Name, p.Category,
                s.ModelKey, s.ModelLabel, r.Wape, r.MaWape, s.HistoryDays, Math.Round(s.ForecastUnits, 1), s.ForecastUpperUnits is { } u ? Math.Round(u, 1) : null,
                s.Available, s.Inbound, s.SafetyStock, s.StockoutDay, s.StockoutDayHigh, s.RecommendedOrderUnits, s.WeeklyPattern, unusual);
        }).OrderBy(r => r.StockoutDay ?? int.MaxValue).ThenBy(r => r.StockoutDayHigh ?? int.MaxValue).ThenByDescending(r => r.RecommendedOrderUnits).ToList();
    }

    private async Task<Dictionary<Guid, string>> ScopeLabelsAsync(IReadOnlyList<ForecastRun> runs, CancellationToken ct)
    {
        var wh = runs.Where(r => r.WarehouseId != null).Select(r => r.WarehouseId!.Value).Distinct().ToList();
        var pr = runs.Where(r => r.ProductId != null).Select(r => r.ProductId!.Value).Distinct().ToList();
        var codes = await db.Warehouses.AsNoTracking().Where(w => wh.Contains(w.Id)).ToDictionaryAsync(w => w.Id, w => w.Code, ct);
        var skus = await db.Products.AsNoTracking().Where(p => pr.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Sku, ct);
        return runs.ToDictionary(r => r.Id, r =>
        {
            var parts = new List<string>();
            if (r.WarehouseId is { } w) parts.Add(codes.GetValueOrDefault(w, "?"));
            if (r.Category is { } c) parts.Add(c);
            if (r.ProductId is { } p) parts.Add(skus.GetValueOrDefault(p, "?"));
            return parts.Count == 0 ? "All positions" : string.Join(" · ", parts);
        });
    }

    private static ForecastRunSummaryDto Summary(ForecastRun r, int atRisk, string scope) =>
        new(r.Id, r.Number, r.Status.ToString(), r.HorizonDays, scope, r.ForcedModel, r.PositionsInScope, r.PositionsForecast, r.PositionsSkipped, atRisk,
            r.RequestedByName, r.CreatedAt, r.CompletedAt, r.Error);

    private static List<string> Method(ForecastRun r) =>
    [
        "History: units sold per day (IST) from the ledger, from each position's first recorded movement to yesterday. Imported sales history counts; today's partial sales do not.",
        r.ForcedModel is null
            ? "Every eligible model is backtested on each position and the one with the lowest WAPE is used for that position."
            : $"One model ({r.ForcedModel}) is used for every position, so it can be compared with the best-per-position run.",
        $"Intervals: the {r.IntervalLevel:P0} range of the chosen model's backtest errors on that position, added to the forecast. They reflect past accuracy, not a guarantee.",
        "Stock-out day: the first day projected stock (available + scheduled arrivals − forecast) falls below zero; the pessimistic case uses the interval's upper bound.",
        $"Recommended order: forecast over supplier lead time + {ReviewPeriodDays} days, plus safety stock, less available stock and arrivals due in that window.",
    ];

    private static ForecastPointDto ToDto(ForecastPoint p) => new(p.Day, Math.Round(p.Predicted, 2), p.Lower is { } l ? Math.Round(l, 2) : null,
        p.Upper is { } u ? Math.Round(u, 2) : null, p.Actual);

    public static DateOnly IstDate(DateTimeOffset t) => DateOnly.FromDateTime(t.ToOffset(DemandModel.Ist).DateTime);
    public static DateTimeOffset IstStartUtc(DateOnly d) => new DateTimeOffset(d.ToDateTime(TimeOnly.MinValue), DemandModel.Ist).ToUniversalTime();
    private static decimal D(double v) => double.IsFinite(v) ? (decimal)Math.Round(v, 6) : 0m;
    private static decimal? N(double? v) => v is { } x && double.IsFinite(x) ? (decimal)Math.Round(x, 6) : null;
}
