using System.Text.Json;
using System.Text.Json.Serialization;

namespace Metaspatial.Application.Intelligence;

/// <summary>
/// The internal ML and optimisation service (Python). It computes; it never reads or writes business data. The API sends it the
/// data a calculation needs and stores what comes back. Wire names are snake_case (the client converts).
/// </summary>
public interface IMlService
{
    bool Enabled { get; }
    Task<MlInfo> InfoAsync(CancellationToken ct);
    Task<MlForecastResponse> ForecastAsync(MlForecastRequest request, CancellationToken ct);
    /// <summary>kind: transfers | procurement | logistics. The payload and result are the service's JSON documents.</summary>
    Task<JsonElement> OptimiseAsync(string kind, object request, CancellationToken ct);
    Task<MlExtraction> ExtractAsync(Stream content, string fileName, CancellationToken ct);
    Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, bool query, CancellationToken ct);
    Task<IReadOnlyList<double>> RerankAsync(string query, IReadOnlyList<string> passages, CancellationToken ct);
}

/// <summary>The ML service is not configured or not reachable. Core operations are unaffected; the feature reports why it is unavailable.</summary>
public sealed class MlUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>The ML service rejected the request as invalid (its 422), with the problems it listed.</summary>
public sealed class MlRejectedException(string message, IReadOnlyList<string> problems) : Exception(message)
{
    public IReadOnlyList<string> Problems { get; } = problems;
}

/// <summary>Used when no ML service is configured (Ml:BaseUrl empty).</summary>
public sealed class DisabledMlService : IMlService
{
    private const string Message = "The ML service is not configured (Ml:BaseUrl). Forecasting, optimisation and document search need it; see docs/DEPLOYMENT_GUIDE.md.";
    public bool Enabled => false;
    public Task<MlInfo> InfoAsync(CancellationToken ct) => throw new MlUnavailableException(Message);
    public Task<MlForecastResponse> ForecastAsync(MlForecastRequest request, CancellationToken ct) => throw new MlUnavailableException(Message);
    public Task<JsonElement> OptimiseAsync(string kind, object request, CancellationToken ct) => throw new MlUnavailableException(Message);
    public Task<MlExtraction> ExtractAsync(Stream content, string fileName, CancellationToken ct) => throw new MlUnavailableException(Message);
    public Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, bool query, CancellationToken ct) => throw new MlUnavailableException(Message);
    public Task<IReadOnlyList<double>> RerankAsync(string query, IReadOnlyList<string> passages, CancellationToken ct) => throw new MlUnavailableException(Message);
}

public sealed record MlModelInfo(string Key, string Label, int MinHistoryDays, bool Attribution);
public sealed record MlInfo(string ServiceVersion, string ForecastModelVersion, IReadOnlyList<MlModelInfo> ForecastModels, IReadOnlyList<string> Optimisers,
    string Solver, string EmbeddingModel, int EmbeddingDimensions);

public sealed record MlSeries(string Id, string Start, IReadOnlyList<double> Values);
public sealed record MlForecastRequest(int HorizonDays, double IntervalLevel, IReadOnlyList<string>? Models, string? ForceModel, bool Explain,
    IReadOnlyList<MlSeries> Series);

public sealed record MlModelScore(double Mae, double Rmse, double? Wape, double? Mase, double Bias, int Points, int Folds, double AbsError, double AbsActual);
public sealed record MlPattern(bool Detected, [property: JsonPropertyName("acf_7")] double? Acf7, double? Threshold, string? Reason);
public sealed record MlUnusualDay(string Date, double Units, double RobustZ);
public sealed record MlFeature(string Name, double MeanAbsContribution, double MeanContribution, double? MeanValue);
public sealed record MlAttribution(string Method, double BaseValue, IReadOnlyList<MlFeature> Features);
public sealed record MlBacktest(string FirstDay, IReadOnlyList<double> Actual, IReadOnlyList<double> Predicted);
public sealed record MlSeriesForecast(string Id, string Model, string ModelLabel, string SelectionReason, int HistoryDays, double HistoryUnits, string FirstDay,
    IReadOnlyList<double> Point, IReadOnlyList<double>? Lower, IReadOnlyList<double>? Upper, string? IntervalNote,
    IReadOnlyDictionary<string, MlModelScore> Evaluation, MlPattern WeeklyPattern, IReadOnlyList<MlUnusualDay> UnusualDays, MlAttribution? Attribution,
    MlBacktest? BacktestActuals);
public sealed record MlInsufficient(string Id, int Days, string Reason);
public sealed record MlBacktestPlan(int TestDays, int Folds, string? Note);
public sealed record MlModelNote(string Key, string Label, string? Note);
public sealed record MlForecastResponse(string ModelVersion, string GeneratedAt, int HorizonDays, double IntervalLevel, MlBacktestPlan Backtest,
    IReadOnlyList<MlModelNote> Models, IReadOnlyList<MlSeriesForecast> Series, IReadOnlyList<MlInsufficient> Insufficient, int ElapsedMs);

public sealed record MlChunk(int Index, int? Page, int Start, int End, string Text, float[] Embedding);
public sealed record MlExtraction(string Kind, int Characters, IReadOnlyList<string> Warnings, IReadOnlyList<MlChunk> Chunks, string EmbeddingModel, int Dimensions);
