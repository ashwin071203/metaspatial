namespace Metaspatial.Domain.Procurement;

/// <summary>
/// The simulated economics of buying from a supplier. Every figure is deterministic for its inputs, so quotes, deliveries and
/// supplier history can be reproduced and explained. Rates are illustrative for road freight in India (2026), not market data.
/// </summary>
public static class SourcingModel
{
    /// <summary>Road distance is longer than the great-circle distance; 1.25 is a common planning factor.</summary>
    public const double RoadFactor = 1.25;
    public const double AverageSpeedKmh = 45;
    public const double HandlingHours = 4;
    /// <summary>Part-load (LTL) freight rate in ₹ per m³ per km, with a minimum charge per consignment.</summary>
    public const decimal FreightPerM3Km = 2.4m;
    public const decimal MinimumFreight = 3500m;
    /// <summary>Prior on-time rate used to smooth a supplier's record while it is short (Laplace smoothing with weight 2).</summary>
    public const decimal PriorOnTime = 0.8m;
    public const int PriorWeight = 2;
    /// <summary>How much a supplier's late-delivery rate inflates its quote when comparing (50% of landed cost at 0% on time).</summary>
    public const decimal LatenessPenalty = 0.5m;

    public static double DistanceKm(double lat1, double lon1, double lat2, double lon2)
    {
        static double Rad(double d) => d * Math.PI / 180;
        var dLat = Rad(lat2 - lat1);
        var dLon = Rad(lon2 - lon1);
        var a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) + Math.Cos(Rad(lat1)) * Math.Cos(Rad(lat2)) * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        return Math.Round(6371 * 2 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1 - a)) * RoadFactor, 0);
    }

    public static double TransitHours(double km) => Math.Round(km / AverageSpeedKmh + HandlingHours, 1);

    public static decimal Freight(decimal volumeM3, double km) => Math.Round(Math.Max(MinimumFreight, volumeM3 * (decimal)km * FreightPerM3Km), 0);

    /// <summary>Unit price: standard cost × the supplier's index × a quote-specific factor in [0.98, 1.03], less a volume discount.</summary>
    public static decimal UnitPrice(decimal standardCost, decimal priceIndex, double jitter, int units)
    {
        var list = standardCost * priceIndex * (0.98m + 0.05m * (decimal)jitter);
        var discount = standardCost * units switch { >= 2000 => 0.04m, >= 500 => 0.02m, _ => 0m };
        return Math.Round(list - discount, 2);
    }

    /// <summary>Lead time from order to promised delivery: processing days + road transit, ± up to 12 hours.</summary>
    public static int LeadTimeHours(int leadTimeDays, double transitHours, double jitter) =>
        (int)Math.Round(leadTimeDays * 24 + transitHours + (jitter - 0.5) * 24);

    /// <summary>How late a delivery actually is: on time with probability = reliability, otherwise 12–72 hours late.</summary>
    public static TimeSpan Slip(decimal reliability, double onTimeDraw, double sizeDraw) =>
        (decimal)onTimeDraw < reliability ? TimeSpan.Zero : TimeSpan.FromHours(Math.Round(12 + sizeDraw * 60));

    /// <summary>Smoothed on-time rate from a record of deliveries.</summary>
    public static decimal OnTimeRate(int onTime, int delivered) => Math.Round((onTime + PriorOnTime * PriorWeight) / (delivered + PriorWeight), 4);

    public static decimal RiskAdjusted(decimal landedTotal, decimal onTimeRate) => Math.Round(landedTotal * (1 + (1 - onTimeRate) * LatenessPenalty), 2);

    /// <summary>SplitMix64 hash of (a, b, salt) to [0, 1); stable across processes and platforms.</summary>
    public static double Draw(Guid a, Guid b, int salt)
    {
        Span<byte> x = stackalloc byte[16], y = stackalloc byte[16];
        a.TryWriteBytes(x);
        b.TryWriteBytes(y);
        var h = BitConverter.ToUInt64(x[..8]) ^ BitConverter.ToUInt64(x[8..]) ^ (BitConverter.ToUInt64(y[..8]) * 0x9E3779B97F4A7C15UL)
                ^ BitConverter.ToUInt64(y[8..]) ^ ((ulong)salt * 0xD1B54A32D192ED03UL);
        h = (h ^ (h >> 30)) * 0xBF58476D1CE4E5B9UL;
        h = (h ^ (h >> 27)) * 0x94D049BB133111EBUL;
        h ^= h >> 31;
        return (h >> 11) * (1.0 / (1UL << 53));
    }
}
