namespace Metaspatial.Contracts.Overview;

/// <param name="Format">currency | percent | number | days</param>
/// <param name="Tone">positive | warning | critical | neutral</param>
public sealed record KpiDto(string Key, string Label, decimal Value, string Format, string Tone, string Formula, string Explanation,
    string? Link);

public sealed record OverviewDto(DateTimeOffset SimulationTime, IReadOnlyList<KpiDto> Kpis);
