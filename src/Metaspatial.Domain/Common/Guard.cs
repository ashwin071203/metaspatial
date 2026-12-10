using System.Text.RegularExpressions;

namespace Metaspatial.Domain.Common;

/// <summary>Input rules shared by master data: trimmed required text, short codes, numeric ranges.</summary>
public static partial class Guard
{
    public static string Text(string? value, string field, int max)
    {
        var v = (value ?? "").Trim();
        if (v.Length == 0) throw new DomainException($"{field} is required.");
        if (v.Length > max) throw new DomainException($"{field} can be at most {max} characters.");
        return v;
    }

    public static string? OptionalText(string? value, string field, int max)
    {
        var v = (value ?? "").Trim();
        if (v.Length == 0) return null;
        if (v.Length > max) throw new DomainException($"{field} can be at most {max} characters.");
        return v;
    }

    /// <summary>An identifier people type and read: letters, digits and - _ . / (stored in upper case).</summary>
    public static string Code(string? value, string field, int max, bool upper = true)
    {
        var v = Text(value, field, max);
        if (upper) v = v.ToUpperInvariant();
        if (!CodePattern().IsMatch(v)) throw new DomainException($"{field} may contain only letters, digits and - _ . /");
        return v;
    }

    public static decimal Positive(decimal value, string field, decimal max)
    {
        if (value <= 0) throw new DomainException($"{field} must be greater than zero.");
        if (value > max) throw new DomainException($"{field} must be at most {max:G}.");
        return value;
    }

    public static decimal NonNegative(decimal value, string field, decimal max)
    {
        if (value < 0) throw new DomainException($"{field} cannot be negative.");
        if (value > max) throw new DomainException($"{field} must be at most {max:G}.");
        return value;
    }

    public static (double Lat, double Lon) Coordinates(double latitude, double longitude)
    {
        if (double.IsNaN(latitude) || latitude is < -90 or > 90) throw new DomainException("Latitude must be between -90 and 90.");
        if (double.IsNaN(longitude) || longitude is < -180 or > 180) throw new DomainException("Longitude must be between -180 and 180.");
        return (latitude, longitude);
    }

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9_./-]*$")]
    private static partial Regex CodePattern();
}
