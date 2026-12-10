using System.Text.Json;
using Metaspatial.Application.Intelligence;

namespace Metaspatial.Tests.Api;

/// <summary>
/// Test double for the ML service, so the .NET orchestration (history from the ledger, persistence, risk, permissions, failures)
/// can be tested without Python. Its forecast is deliberately trivial and predictable: the trailing 28-day mean, ±20%.
/// The real models are tested in ml/tests, and these API tests also run against the real service when ML_TEST_URL is set.
/// </summary>
public sealed class ScriptedMlService : IMlService
{
    public bool Enabled => true;
    /// <summary>Set to make the next forecast call fail as if the service were down.</summary>
    public bool FailNext { get; set; }
    public List<MlForecastRequest> Requests { get; } = [];

    public Task<MlInfo> InfoAsync(CancellationToken ct) => Task.FromResult(new MlInfo("test", "test-1", [new("moving_average", "Moving average", 7, false)],
        ["transfers"], "none", "none", 384));

    public Task<MlForecastResponse> ForecastAsync(MlForecastRequest request, CancellationToken ct)
    {
        lock (Requests) Requests.Add(request);
        if (FailNext)
        {
            FailNext = false;
            throw new MlUnavailableException("The ML service is not reachable. Check that it is running (docker compose up -d ml).");
        }
        var series = new List<MlSeriesForecast>();
        var insufficient = new List<MlInsufficient>();
        foreach (var s in request.Series)
        {
            if (s.Values.Count < 28) { insufficient.Add(new(s.Id, s.Values.Count, $"{s.Values.Count} days of sales history; at least 28 are needed.")); continue; }
            if (s.Values.Sum() == 0) { insufficient.Add(new(s.Id, s.Values.Count, "No units sold in the recorded history.")); continue; }
            var mean = s.Values.TakeLast(28).Average();
            var point = Enumerable.Repeat(mean, request.HorizonDays).ToList();
            var start = DateOnly.Parse(s.Start);
            var last14 = s.Values.TakeLast(14).ToList();
            series.Add(new MlSeriesForecast(s.Id, "moving_average", "Moving average", "Lowest WAPE in backtesting", s.Values.Count, s.Values.Sum(),
                start.AddDays(s.Values.Count).ToString("yyyy-MM-dd"), point, point.Select(v => v * 0.8).ToList(), point.Select(v => v * 1.2).ToList(), null,
                new Dictionary<string, MlModelScore>
                {
                    ["moving_average"] = new(1, 1.2, 0.2, 0.9, 0.1, 14, 1, 14, 70),
                    ["seasonal_naive"] = new(1.5, 1.8, 0.3, 1.1, -0.2, 14, 1, 21, 70),
                },
                new MlPattern(false, 0.01, 0.2, null), [], null,
                new MlBacktest(start.AddDays(s.Values.Count - 14).ToString("yyyy-MM-dd"), last14, last14.Select(_ => mean).ToList())));
        }
        return Task.FromResult(new MlForecastResponse("test-1", DateTimeOffset.UtcNow.ToString("O"), request.HorizonDays, request.IntervalLevel,
            new MlBacktestPlan(14, 1, null), [new("moving_average", "Moving average", null), new("seasonal_naive", "Seasonal naive", null)],
            series, insufficient, 5));
    }

    public List<(string Kind, JsonElement Request)> Optimisations { get; } = [];

    /// <summary>
    /// A transparent stand-in for the solver: transfers send each need from the first lane whose source has surplus (OPTIMAL);
    /// procurement buys each need from the first eligible supplier and reports FEASIBLE, not proven optimal; logistics puts each
    /// request on the first truck at its origin. The real CP-SAT models are tested in ml/tests.
    /// </summary>
    public Task<JsonElement> OptimiseAsync(string kind, object request, CancellationToken ct)
    {
        var req = JsonSerializer.SerializeToElement(request);
        lock (Optimisations) Optimisations.Add((kind, req));
        if (FailNext)
        {
            FailNext = false;
            throw new MlUnavailableException("The ML service is not reachable. Check that it is running (docker compose up -d ml).");
        }
        object result = kind switch
        {
            "transfers" => Transfers(req),
            "procurement" => Procurement(req),
            _ => Logistics(req),
        };
        return Task.FromResult(JsonSerializer.SerializeToElement(result));
    }

    private static object Transfers(JsonElement r)
    {
        var positions = r.GetProperty("positions").EnumerateArray().Select(p => new
        {
            Site = p.GetProperty("site_id").GetString()!, Product = p.GetProperty("product_id").GetString()!,
            Own = p.GetProperty("safety_stock").GetDouble() + p.GetProperty("forecast_units").GetDouble(),
            Available = p.GetProperty("available").GetDouble(), Inbound = p.GetProperty("inbound").GetDouble(),
        }).ToList();
        var lanes = r.GetProperty("lanes").EnumerateArray().ToList();
        var vehicles = r.GetProperty("vehicles").EnumerateArray().ToList();
        var moves = new List<object>();
        var shortages = new List<object>();
        double transport = 0, baseline = 0;
        foreach (var need in positions.Where(p => p.Own - p.Available - p.Inbound > 0))
        {
            var units = (int)Math.Ceiling(need.Own - need.Available - need.Inbound);
            baseline += units * 50;
            var lane = lanes.FirstOrDefault(l => l.GetProperty("to").GetString() == need.Site && positions.Any(p => p.Site == l.GetProperty("from").GetString()
                && p.Product == need.Product && p.Available - Math.Max(0, p.Own - p.Inbound) >= units));
            var truck = lane.ValueKind == JsonValueKind.Object
                ? vehicles.FirstOrDefault(v => v.GetProperty("site_id").GetString() == lane.GetProperty("from").GetString()) : default;
            if (truck.ValueKind != JsonValueKind.Object)
            {
                shortages.Add(new { site_id = need.Site, product_id = need.Product, units, lost_margin = units * 50.0 });
                continue;
            }
            var cost = lane.GetProperty("distance_km").GetDouble() * truck.GetProperty("cost_per_km").GetDouble();
            transport += cost;
            moves.Add(new
            {
                lane_id = lane.GetProperty("id").GetString(), from = lane.GetProperty("from").GetString(), to = need.Site,
                vehicle_ids = new[] { truck.GetProperty("id").GetString() }, lines = new[] { new { product_id = need.Product, units } }, units,
                volume_m3 = units * 0.2, utilisation = 0.5, transport_cost = cost, transit_hours = lane.GetProperty("transit_hours").GetDouble(),
            });
        }
        var lost = shortages.Sum(x => (double)x.GetType().GetProperty("lost_margin")!.GetValue(x)!);
        return new
        {
            status = "OPTIMAL", proven_optimal = true, gap = 0.0, objective = transport + lost, best_bound = transport + lost, wall_time_s = 0.01,
            objective_description = "Minimise transport cost + lost margin on unmet need",
            constraints = new[] { new { name = "Source surplus", detail = "scripted", count = (int?)1 } }, assumptions = new[] { "scripted" },
            binding = Array.Empty<string>(), moves, shortages, transport_cost = transport, lost_margin = lost, total_cost = transport + lost,
            expected_savings = baseline - transport - lost, baseline = new { key = "do_nothing", transport_cost = 0.0, lost_margin = baseline, total_cost = baseline },
            explanation = $"{moves.Count} lane(s).", alternatives = Array.Empty<object>(),
        };
    }

    private static object Procurement(JsonElement r)
    {
        var suppliers = r.GetProperty("suppliers").EnumerateArray().ToList();
        var orders = new List<object>();
        var shortfall = new List<object>();
        double spend = 0, baseline = 0;
        var k = 0;
        foreach (var n in r.GetProperty("needs").EnumerateArray())
        {
            var units = n.GetProperty("units").GetInt32();
            baseline += units * n.GetProperty("unit_margin").GetDouble();
            var s = suppliers.FirstOrDefault(x => x.GetProperty("lead_time_days").GetInt32() <= n.GetProperty("need_by_days").GetInt32());
            if (s.ValueKind != JsonValueKind.Object)
                shortfall.Add(new { need_index = k, site_id = n.GetProperty("site_id").GetString(), product_id = n.GetProperty("product_id").GetString(), units,
                    lost_margin = units * n.GetProperty("unit_margin").GetDouble() });
            else
            {
                var price = n.GetProperty("unit_cost").GetDouble() * s.GetProperty("price_index").GetDouble();
                spend += units * price;
                orders.Add(new { supplier_id = s.GetProperty("id").GetString(), need_index = k, site_id = n.GetProperty("site_id").GetString(),
                    product_id = n.GetProperty("product_id").GetString(), units, unit_price = price, goods_cost = units * price, order_cost = 0.0,
                    lead_time_days = s.GetProperty("lead_time_days").GetInt32(), excess_units = 0 });
            }
            k++;
        }
        return new
        {
            status = "FEASIBLE", proven_optimal = false, gap = 0.05, objective = 10.0, best_bound = 9.5, wall_time_s = 10.0,
            objective_description = "scripted", constraints = Array.Empty<object>(), assumptions = new[] { "scripted" }, excluded = Array.Empty<object>(),
            baseline = new { key = "do_nothing", lost_margin = baseline, total_cost = baseline }, orders, shortfall, spend, premium = 0.0, holding_cost = 0.0,
            lost_margin = 0.0, total_cost = 10.0, expected_savings = baseline - 10, explanation = $"{orders.Count} order line(s).", alternatives = Array.Empty<object>(),
        };
    }

    private static object Logistics(JsonElement r)
    {
        var vehicles = r.GetProperty("vehicles").EnumerateArray().ToList();
        var trips = new List<object>();
        var unassigned = new List<object>();
        foreach (var q in r.GetProperty("requests").EnumerateArray())
        {
            var v = vehicles.FirstOrDefault(x => x.GetProperty("site_id").GetString() == q.GetProperty("origin").GetString());
            if (v.ValueKind != JsonValueKind.Object) { unassigned.Add(new { request_id = q.GetProperty("id").GetString(), reasons = new[] { "No vehicle." } }); continue; }
            trips.Add(new { vehicle_id = v.GetProperty("id").GetString(), lane_id = "x", from = q.GetProperty("origin").GetString(), to = q.GetProperty("destination").GetString(),
                request_ids = new[] { q.GetProperty("id").GetString() }, volume_m3 = q.GetProperty("volume_m3").GetDouble(), utilisation = 0.5,
                departure_hours = 0.5, arrival_hours = 6.0, cost = 1000.0 });
        }
        return new
        {
            status = "OPTIMAL", proven_optimal = true, gap = 0.0, objective = 1000.0 * trips.Count, best_bound = 1000.0 * trips.Count, wall_time_s = 0.01,
            scope = "Vehicle assignment and consolidation on direct lanes; one trip per vehicle. Not multi-stop routing.", constraints = Array.Empty<object>(),
            assumptions = Array.Empty<string>(), trips, unassigned, transport_cost = 1000.0 * trips.Count,
            baseline = new { key = "one_truck_per_request", transport_cost = 1000.0 * trips.Count }, expected_savings = 0.0,
            explanation = $"{trips.Count} truck(s).", alternatives = Array.Empty<object>(),
        };
    }
    // ── Documents ───────────────────────────────────────────────────────────────────────────────────────
    // Text files only: paragraphs (blank-line separated) become chunks. Embeddings are a hashed bag of words (384 dims,
    // unit length), so passages sharing words with a question are similar. Reranking scores 2·(shared words) − 3, so a
    // passage sharing no word with the question falls below the copilot's relevance floor (−2).

    /// <summary>Set to make the next embedding call fail as if the service were down (upload still needs extraction).</summary>
    public bool FailNextEmbed { get; set; }

    public async Task<MlExtraction> ExtractAsync(Stream content, string fileName, CancellationToken ct)
    {
        using var reader = new StreamReader(content);
        var text = await reader.ReadToEndAsync(ct);
        if (!fileName.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) && !fileName.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
            throw new MlRejectedException("Unsupported file type. Upload PDF, DOCX, TXT, Markdown or CSV.", []);
        var chunks = new List<MlChunk>();
        var pos = 0;
        foreach (var para in text.Replace("\r\n", "\n").Split("\n\n"))
        {
            var start = text.Replace("\r\n", "\n").IndexOf(para, pos, StringComparison.Ordinal);
            pos = start + para.Length;
            if (para.Trim().Length == 0) continue;
            chunks.Add(new MlChunk(chunks.Count, null, start, pos, para.Trim(), Vector(para)));
        }
        return new MlExtraction("text", text.Length, [], chunks, "scripted-hash-384", 384);
    }

    public Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, bool query, CancellationToken ct)
    {
        if (FailNextEmbed)
        {
            FailNextEmbed = false;
            throw new MlUnavailableException("The ML service is not reachable. Check that it is running (docker compose up -d ml).");
        }
        return Task.FromResult<IReadOnlyList<float[]>>(texts.Select(Vector).ToList());
    }

    public Task<IReadOnlyList<double>> RerankAsync(string query, IReadOnlyList<string> passages, CancellationToken ct)
    {
        var q = Words(query).ToHashSet();
        return Task.FromResult<IReadOnlyList<double>>(passages.Select(p => 2.0 * Words(p).Distinct().Count(q.Contains) - 3).ToList());
    }

    private static readonly HashSet<string> Stop = ["the", "and", "for", "what", "which", "with", "are", "our", "how", "does", "that", "this", "from", "is", "of", "to", "a", "in"];
    private static IEnumerable<string> Words(string s) => System.Text.RegularExpressions.Regex.Matches(s.ToLowerInvariant(), "[a-z0-9]+")
        .Select(m => m.Value).Where(w => w.Length > 2 && !Stop.Contains(w));

    private static float[] Vector(string s)
    {
        var v = new float[384];
        foreach (var w in Words(s))
        {
            var h = 0u;
            foreach (var ch in w) h = (h ^ ch) * 16777619u;
            v[h % 384] += 1;
        }
        var norm = Math.Sqrt(v.Sum(x => (double)x * x));
        if (norm == 0) v[0] = 1;
        else for (var i = 0; i < v.Length; i++) v[i] = (float)(v[i] / norm);
        return v;
    }
}
