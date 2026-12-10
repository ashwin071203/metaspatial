using System.Globalization;
using System.Text;

namespace Metaspatial.Application.MasterData;

/// <summary>
/// RFC 4180 CSV: comma-separated (semicolon or tab when the header uses them), double quotes around fields that contain
/// separators, quotes or line breaks, "" for a literal quote. A UTF-8 byte-order mark is ignored.
/// </summary>
public static class Csv
{
    public const int MaxRows = 5000;
    public const int MaxBytes = 2 * 1024 * 1024;

    public static List<string[]> Parse(string text)
    {
        if (text.Length > 0 && text[0] == '﻿') text = text[1..];
        var firstLine = text.Split('\n', 2)[0];
        var sep = firstLine.Count(c => c == ',') switch
        {
            0 when firstLine.Contains(';') => ';',
            0 when firstLine.Contains('\t') => '\t',
            _ => ',',
        };
        var rows = new List<string[]>();
        var row = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                    else quoted = false;
                }
                else field.Append(c);
                continue;
            }
            if (c == '"' && field.Length == 0) quoted = true;
            else if (c == sep) { row.Add(field.ToString()); field.Clear(); }
            else if (c == '\r') { }
            else if (c == '\n') { row.Add(field.ToString()); field.Clear(); rows.Add([.. row]); row.Clear(); }
            else field.Append(c);
        }
        if (field.Length > 0 || row.Count > 0) { row.Add(field.ToString()); rows.Add([.. row]); }
        return rows;
    }

    public static string Field(string? value)
    {
        value ??= "";
        return value.IndexOfAny([',', '"', '\n', '\r', ';']) >= 0 ? $"\"{value.Replace("\"", "\"\"")}\"" : value;
    }

    public static string Line(IEnumerable<string?> values) => string.Join(",", values.Select(Field));

    public static string NormalizeHeader(string header) =>
        string.Concat(header.Trim().ToLowerInvariant().Select(c => c is ' ' or '-' ? '_' : c));

    public static bool TryDecimal(string s, out decimal value) =>
        decimal.TryParse(s.Trim().Replace("₹", ""), NumberStyles.Number, CultureInfo.InvariantCulture, out value);

    public static bool TryInt(string s, out int value)
    {
        value = 0;
        if (!TryDecimal(s, out var d) || d != Math.Floor(d) || d is > int.MaxValue or < int.MinValue) return false;
        value = (int)d;
        return true;
    }

    public static bool TryDouble(string s, out double value) =>
        double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
}
