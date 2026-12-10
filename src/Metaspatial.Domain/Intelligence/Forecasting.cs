using Metaspatial.Domain.Common;

namespace Metaspatial.Domain.Intelligence;

public enum RunStatus { Queued, Running, Completed, Failed }

/// <summary>
/// One demand-forecast run over a set of stock positions. It records what went in (the history window, a fingerprint of the
/// exact input, how many positions were forecast or skipped) and what produced the result (model and service versions), so any
/// forecast can be traced back to its data and its model.
/// </summary>
public sealed class ForecastRun : Entity, IWorkspaceScoped
{
    public static readonly int[] Horizons = [7, 14, 30, 90];
    private ForecastRun() { }

    public ForecastRun(Guid workspaceId, string number, int horizonDays, decimal intervalLevel, Guid? warehouseId, string? category, Guid? productId,
        string? forcedModel, Guid requestedByUserId, string requestedByName, DateTimeOffset now)
    {
        if (!Horizons.Contains(horizonDays)) throw new DomainException("The horizon must be 7, 14, 30 or 90 days.");
        if (intervalLevel is < 0.5m or > 0.99m) throw new DomainException("The interval level must be between 50% and 99%.");
        WorkspaceId = workspaceId;
        Number = number;
        HorizonDays = horizonDays;
        IntervalLevel = intervalLevel;
        WarehouseId = warehouseId;
        Category = Guard.OptionalText(category, "Category", 32);
        ProductId = productId;
        ForcedModel = Guard.OptionalText(forcedModel, "Model", 32);
        RequestedByUserId = requestedByUserId;
        RequestedByName = requestedByName;
        CreatedAt = now;
        Status = RunStatus.Queued;
    }

    public Guid WorkspaceId { get; private set; }
    public string Number { get; private set; } = "";
    public int HorizonDays { get; private set; }
    public decimal IntervalLevel { get; private set; }
    public Guid? WarehouseId { get; private set; }
    public string? Category { get; private set; }
    public Guid? ProductId { get; private set; }
    /// <summary>Set when the user asked for one model for every position (to compare models) instead of the best per position.</summary>
    public string? ForcedModel { get; private set; }
    public RunStatus Status { get; private set; }
    public Guid RequestedByUserId { get; private set; }
    public string RequestedByName { get; private set; } = "";
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? StartedAt { get; private set; }
    public DateTimeOffset? CompletedAt { get; private set; }

    /// <summary>First forecast day (the workspace's date at run time; today's partial sales are excluded from the history).</summary>
    public DateOnly? FirstForecastDay { get; private set; }
    public DateOnly? HistoryFrom { get; private set; }
    public DateOnly? HistoryTo { get; private set; }
    /// <summary>SHA-256 of the exact series sent to the model, so a result can be matched to its input.</summary>
    public string? InputFingerprint { get; private set; }
    public int PositionsInScope { get; private set; }
    public int PositionsForecast { get; private set; }
    public int PositionsSkipped { get; private set; }
    public string? ModelVersion { get; private set; }
    public string? ServiceVersion { get; private set; }
    public int? BacktestTestDays { get; private set; }
    public int? BacktestFolds { get; private set; }
    public string? BacktestNote { get; private set; }
    public int? ElapsedMs { get; private set; }
    public string? Error { get; private set; }
    /// <summary>Models evaluated, and why any were not (short history, failure).</summary>
    public string ModelNotesJson { get; private set; } = "[]";
    /// <summary>Positions that could not be forecast, each with the reason (e.g. too little history).</summary>
    public string SkippedJson { get; private set; } = "[]";

    public List<ForecastSeries> Series { get; private set; } = [];

    public void Start(DateTimeOffset now)
    {
        if (Status != RunStatus.Queued) throw new DomainException($"{Number} has already started.");
        Status = RunStatus.Running;
        StartedAt = now;
    }

    public void SetInput(DateOnly firstForecastDay, DateOnly? historyFrom, DateOnly? historyTo, string fingerprint, int inScope)
    {
        FirstForecastDay = firstForecastDay;
        HistoryFrom = historyFrom;
        HistoryTo = historyTo;
        InputFingerprint = fingerprint;
        PositionsInScope = inScope;
    }

    public void Complete(DateTimeOffset now, string modelVersion, string serviceVersion, int? testDays, int? folds, string? backtestNote,
        int elapsedMs, string modelNotesJson, string skippedJson, int skipped)
    {
        if (Status != RunStatus.Running) throw new DomainException($"{Number} is not running.");
        Status = RunStatus.Completed;
        CompletedAt = now;
        ModelVersion = modelVersion;
        ServiceVersion = serviceVersion;
        BacktestTestDays = testDays;
        BacktestFolds = folds;
        BacktestNote = backtestNote;
        ElapsedMs = elapsedMs;
        ModelNotesJson = modelNotesJson;
        SkippedJson = skippedJson;
        PositionsForecast = Series.Count;
        PositionsSkipped = skipped;
    }

    public void Fail(DateTimeOffset now, string error)
    {
        Status = RunStatus.Failed;
        CompletedAt = now;
        Error = error.Length > 1000 ? error[..1000] : error;
    }
}

/// <summary>The forecast for one stock position within a run, with the model chosen for it and the stock-out risk it implies.</summary>
public sealed class ForecastSeries : Entity, IWorkspaceScoped
{
    private ForecastSeries() { }

    public ForecastSeries(Guid workspaceId, Guid runId, Guid warehouseId, Guid productId, string modelKey, string modelLabel, string selectionReason,
        int historyDays, decimal historyUnits, bool weeklyPattern, decimal? weeklyAcf, string? intervalNote, string unusualDaysJson)
    {
        WorkspaceId = workspaceId;
        RunId = runId;
        WarehouseId = warehouseId;
        ProductId = productId;
        ModelKey = modelKey;
        ModelLabel = modelLabel;
        SelectionReason = selectionReason;
        HistoryDays = historyDays;
        HistoryUnits = historyUnits;
        WeeklyPattern = weeklyPattern;
        WeeklyAcf = weeklyAcf;
        IntervalNote = intervalNote;
        UnusualDaysJson = unusualDaysJson;
    }

    public Guid WorkspaceId { get; private set; }
    public Guid RunId { get; private set; }
    public Guid WarehouseId { get; private set; }
    public Guid ProductId { get; private set; }
    public string ModelKey { get; private set; } = "";
    public string ModelLabel { get; private set; } = "";
    public string SelectionReason { get; private set; } = "";
    public int HistoryDays { get; private set; }
    public decimal HistoryUnits { get; private set; }
    public bool WeeklyPattern { get; private set; }
    public decimal? WeeklyAcf { get; private set; }
    public string? IntervalNote { get; private set; }
    public string UnusualDaysJson { get; private set; } = "[]";

    // Stock-out risk and replenishment, from the stock position at run time.
    public int Available { get; private set; }
    public int Inbound { get; private set; }
    public int SafetyStock { get; private set; }
    public decimal ForecastUnits { get; private set; }
    public decimal? ForecastUpperUnits { get; private set; }
    /// <summary>Day offset (0 = first forecast day) on which projected stock runs out at the point forecast; null if it does not.</summary>
    public int? StockoutDay { get; private set; }
    /// <summary>The same at the interval's upper bound (a pessimistic case); null when no interval or no stock-out.</summary>
    public int? StockoutDayHigh { get; private set; }
    public int RecommendedOrderUnits { get; private set; }
    public int LeadTimeDays { get; private set; }
    public string ReplenishmentBasis { get; private set; } = "";

    public List<ForecastEvaluation> Evaluations { get; private set; } = [];
    public List<ForecastPoint> Points { get; private set; } = [];
    public List<FeatureAttribution> Attributions { get; private set; } = [];

    public void SetRisk(int available, int inbound, int safetyStock, decimal forecastUnits, decimal? forecastUpper, int? stockoutDay, int? stockoutDayHigh,
        int recommendedOrderUnits, int leadTimeDays, string basis)
    {
        if (recommendedOrderUnits < 0) throw new DomainException("A recommended order cannot be negative.");
        Available = available;
        Inbound = inbound;
        SafetyStock = safetyStock;
        ForecastUnits = forecastUnits;
        ForecastUpperUnits = forecastUpper;
        StockoutDay = stockoutDay;
        StockoutDayHigh = stockoutDayHigh;
        RecommendedOrderUnits = recommendedOrderUnits;
        LeadTimeDays = leadTimeDays;
        ReplenishmentBasis = basis;
    }
}

/// <summary>Backtest accuracy of one model on one position. WAPE and MASE are null when they are undefined (no demand, no variation).</summary>
public sealed class ForecastEvaluation : Entity
{
    private ForecastEvaluation() { }

    public ForecastEvaluation(Guid seriesId, string modelKey, decimal mae, decimal rmse, decimal? wape, decimal? mase, decimal bias, int points, int folds,
        decimal sumAbsError, decimal sumAbsActual, bool selected)
    {
        SeriesId = seriesId;
        ModelKey = modelKey;
        Mae = mae;
        Rmse = rmse;
        Wape = wape;
        Mase = mase;
        Bias = bias;
        Points = points;
        Folds = folds;
        SumAbsError = sumAbsError;
        SumAbsActual = sumAbsActual;
        Selected = selected;
    }

    public Guid SeriesId { get; private set; }
    public string ModelKey { get; private set; } = "";
    public decimal Mae { get; private set; }
    public decimal Rmse { get; private set; }
    public decimal? Wape { get; private set; }
    public decimal? Mase { get; private set; }
    public decimal Bias { get; private set; }
    public int Points { get; private set; }
    public int Folds { get; private set; }
    /// <summary>Σ|error| and Σ|actual| over the backtest points, so WAPE can be aggregated exactly across positions.</summary>
    public decimal SumAbsError { get; private set; }
    public decimal SumAbsActual { get; private set; }
    public bool Selected { get; private set; }
}

public enum ForecastPointKind { Forecast, Backtest }

/// <summary>
/// A daily value. Forecast points carry the prediction and its interval. Backtest points are the latest held-out fold:
/// what the model predicted for days it never saw, next to what actually sold.
/// </summary>
public sealed class ForecastPoint : Entity
{
    private ForecastPoint() { }

    public ForecastPoint(Guid seriesId, ForecastPointKind kind, DateOnly day, decimal predicted, decimal? lower, decimal? upper, decimal? actual)
    {
        SeriesId = seriesId;
        Kind = kind;
        Day = day;
        Predicted = predicted;
        Lower = lower;
        Upper = upper;
        Actual = actual;
    }

    public Guid SeriesId { get; private set; }
    public ForecastPointKind Kind { get; private set; }
    public DateOnly Day { get; private set; }
    public decimal Predicted { get; private set; }
    public decimal? Lower { get; private set; }
    public decimal? Upper { get; private set; }
    public decimal? Actual { get; private set; }
}

/// <summary>
/// How much one model input moved a position's forecast: TreeSHAP values from the model that produced it, averaged over the
/// forecast days, in units per day. Only stored for models that support exact attribution.
/// </summary>
public sealed class FeatureAttribution : Entity
{
    private FeatureAttribution() { }

    public FeatureAttribution(Guid seriesId, string feature, decimal meanAbsContribution, decimal meanContribution, decimal? meanValue, string method,
        decimal baseValue)
    {
        SeriesId = seriesId;
        Feature = feature;
        MeanAbsContribution = meanAbsContribution;
        MeanContribution = meanContribution;
        MeanValue = meanValue;
        Method = method;
        BaseValue = baseValue;
    }

    public Guid SeriesId { get; private set; }
    public string Feature { get; private set; } = "";
    public decimal MeanAbsContribution { get; private set; }
    public decimal MeanContribution { get; private set; }
    public decimal? MeanValue { get; private set; }
    public string Method { get; private set; } = "";
    public decimal BaseValue { get; private set; }
}
