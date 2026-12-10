namespace Metaspatial.Domain.Simulation;

/// <summary>
/// Deterministic customer demand. Each stocking position has a daily multiplier derived from a hash of
/// (position, day), and demand within a day follows store trading hours (09:00–21:00 IST).
/// Units are whole per day, so the result is identical no matter how the clock is stepped.
/// </summary>
public static class DemandModel
{
    public static readonly TimeSpan Ist = TimeSpan.FromHours(5.5);
    private const double OpenHour = 9, CloseHour = 21;

    /// <summary>Units demanded in the half-open interval (from, to].</summary>
    public static int UnitsBetween(Guid key, decimal averageDailyDemand, DateTimeOffset from, DateTimeOffset to)
    {
        if (to <= from || averageDailyDemand <= 0) return 0;
        var (d0, f0) = DayAndFraction(from);
        var (d1, f1) = DayAndFraction(to);
        var total = 0;
        for (var d = d0; d <= d1; d++)
        {
            var day = DayTotal(key, averageDailyDemand, d);
            var start = d == d0 ? Served(day, f0) : 0;
            var end = d == d1 ? Served(day, f1) : day;
            total += end - start;
        }
        return total;
    }

    /// <summary>Total units demanded on a calendar day (IST).</summary>
    public static int DayTotal(Guid key, decimal averageDailyDemand, long dayNumber)
    {
        var date = DateOnly.FromDayNumber((int)dayNumber);
        var weekend = date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday ? 1.15 : 1.0;
        var multiplier = (0.7 + 0.6 * Hash01(key, dayNumber)) * weekend;
        return (int)Math.Round((double)averageDailyDemand * multiplier);
    }

    /// <summary>Fraction (0..1) of a day's demand that has occurred by the given time of day.</summary>
    public static double TradingFraction(double hourOfDay) => Math.Clamp((hourOfDay - OpenHour) / (CloseHour - OpenHour), 0, 1);

    private static int Served(int dayTotal, double hourOfDay) => (int)Math.Floor(dayTotal * TradingFraction(hourOfDay));

    private static (long Day, double Hour) DayAndFraction(DateTimeOffset t)
    {
        var local = t.ToOffset(Ist);
        return (DateOnly.FromDateTime(local.DateTime).DayNumber, local.TimeOfDay.TotalHours);
    }

    /// <summary>SplitMix64-based hash of (key, day) to [0, 1); stable across processes and platforms.</summary>
    private static double Hash01(Guid key, long day)
    {
        Span<byte> bytes = stackalloc byte[16];
        key.TryWriteBytes(bytes);
        var x = BitConverter.ToUInt64(bytes[..8]) ^ BitConverter.ToUInt64(bytes[8..]) ^ (ulong)day * 0x9E3779B97F4A7C15UL;
        x = (x ^ (x >> 30)) * 0xBF58476D1CE4E5B9UL;
        x = (x ^ (x >> 27)) * 0x94D049BB133111EBUL;
        x ^= x >> 31;
        return (x >> 11) * (1.0 / (1UL << 53));
    }
}
