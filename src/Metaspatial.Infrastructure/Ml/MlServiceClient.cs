using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Metaspatial.Application.Intelligence;
using Microsoft.Extensions.Logging;
using Polly.CircuitBreaker;
using Polly.Timeout;

namespace Metaspatial.Infrastructure.Ml;

public sealed class MlOptions
{
    public const string Section = "Ml";
    /// <summary>e.g. http://ml:8090 in compose, http://127.0.0.1:8090 in development. Empty disables ML features.</summary>
    public string? BaseUrl { get; set; }
    /// <summary>Shared secret sent as X-Internal-Token (24+ characters). Comes from configuration or the environment; never committed.</summary>
    public string? InternalToken { get; set; }
    /// <summary>Optional bearer token for a host that fronts the service with its own access control (e.g. a private
    /// Hugging Face Space). Sent as Authorization in addition to X-Internal-Token. From the environment; never committed.</summary>
    public string? BearerToken { get; set; }
    /// <summary>Per-attempt timeout. Forecasting many positions with backtests can take a while.</summary>
    public int TimeoutSeconds { get; set; } = 120;
}

/// <summary>Typed client for the internal ML service. Retries and the circuit breaker come from the resilience pipeline.</summary>
public sealed class MlServiceClient(HttpClient http, ILogger<MlServiceClient> log) : IMlService
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    public bool Enabled => true;

    public Task<MlInfo> InfoAsync(CancellationToken ct) => SendAsync<MlInfo>(() => new HttpRequestMessage(HttpMethod.Get, "v1/info"), ct);

    public Task<MlForecastResponse> ForecastAsync(MlForecastRequest request, CancellationToken ct) =>
        SendAsync<MlForecastResponse>(() => Post("v1/forecast", request), ct);

    public Task<JsonElement> OptimiseAsync(string kind, object request, CancellationToken ct)
    {
        if (kind is not ("transfers" or "procurement" or "logistics")) throw new ArgumentOutOfRangeException(nameof(kind));
        return SendAsync<JsonElement>(() => Post($"v1/optimize/{kind}", request), ct);
    }

    public async Task<MlExtraction> ExtractAsync(Stream content, string fileName, CancellationToken ct)
    {
        // Buffered so a retried attempt can resend the same bytes.
        using var buffer = new MemoryStream();
        await content.CopyToAsync(buffer, ct);
        var bytes = buffer.ToArray();
        return await SendAsync<MlExtraction>(() =>
        {
            var form = new MultipartFormDataContent();
            var file = new ByteArrayContent(bytes);
            file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            form.Add(file, "file", "upload");
            form.Add(new StringContent(fileName), "filename");
            return new HttpRequestMessage(HttpMethod.Post, "v1/documents/extract") { Content = form };
        }, ct);
    }

    public async Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, bool query, CancellationToken ct) =>
        (await SendAsync<EmbedResponse>(() => Post("v1/embed", new { texts, query }), ct)).Vectors;

    public async Task<IReadOnlyList<double>> RerankAsync(string query, IReadOnlyList<string> passages, CancellationToken ct) =>
        (await SendAsync<RerankResponse>(() => Post("v1/rerank", new { query, passages }), ct)).Scores;

    private sealed record EmbedResponse(string Model, int Dimensions, float[][] Vectors);
    private sealed record RerankResponse(string Model, double[] Scores);
    private sealed record Rejection(string? Detail, List<string>? Problems);

    private static HttpRequestMessage Post(string path, object body) =>
        new(HttpMethod.Post, path) { Content = JsonContent.Create(body, body.GetType(), options: Json) };

    private async Task<T> SendAsync<T>(Func<HttpRequestMessage> build, CancellationToken ct)
    {
        HttpResponseMessage response;
        try
        {
            using var request = build();
            response = await http.SendAsync(request, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TimeoutRejectedException or BrokenCircuitException
                                       || (ex is TaskCanceledException && !ct.IsCancellationRequested))
        {
            log.LogWarning(ex, "ML service call failed");
            throw new MlUnavailableException(ex switch
            {
                TimeoutRejectedException or TaskCanceledException => "The ML service did not answer in time. Try a smaller scope or try again.",
                BrokenCircuitException => "The ML service failed repeatedly and is paused for a short while. Try again in a minute.",
                _ => "The ML service is not reachable. Check that it is running (docker compose up -d ml).",
            }, ex);
        }

        using (response)
        {
            if (response.StatusCode == HttpStatusCode.UnprocessableEntity)
            {
                var r = await SafeReadAsync<Rejection>(response, ct);
                var problems = r?.Problems ?? (r?.Detail is { } d ? [d] : ["The ML service rejected the request."]);
                throw new MlRejectedException(r?.Detail ?? "The request is not valid.", problems);
            }
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.ServiceUnavailable)
                throw new MlUnavailableException("The ML service refused the internal token. Set the same ML_INTERNAL_TOKEN for the API and the ML service.");
            if (!response.IsSuccessStatusCode)
                throw new MlUnavailableException($"The ML service returned {(int)response.StatusCode}.");
            return await response.Content.ReadFromJsonAsync<T>(Json, ct)
                   ?? throw new MlUnavailableException("The ML service returned an empty response.");
        }
    }

    private static async Task<TR?> SafeReadAsync<TR>(HttpResponseMessage response, CancellationToken ct)
    {
        try { return await response.Content.ReadFromJsonAsync<TR>(Json, ct); }
        catch (JsonException) { return default; }
    }
}
