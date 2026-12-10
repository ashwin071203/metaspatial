using System.Globalization;
using Metaspatial.Application.Abstractions;
using Metaspatial.Contracts.MasterData;
using Metaspatial.Domain.Common;

namespace Metaspatial.Application.MasterData;

/// <summary>An import file format: its columns, what existing records it matches on, and how one row is applied.</summary>
public sealed record ImportDefinition(string Kind, string Label, string Description, string MatchedOn, IReadOnlyList<ImportColumnDto> Columns)
{
    public ImportKindDto ToDto() => new(Kind, Label, Description, MatchedOn, Columns);

    /// <summary>A file with the header row and one example row.</summary>
    public string Template() =>
        Csv.Line(Columns.Select(c => c.Name)) + "\r\n" + Csv.Line(Columns.Select(c => c.Example)) + "\r\n";
}

/// <summary>One data row; values are read by column name and every problem names the column.</summary>
public sealed class ImportRow(int number, IReadOnlyDictionary<string, int> columns, string[] cells)
{
    public int Number { get; } = number;

    public string? Opt(string column)
    {
        if (!columns.TryGetValue(column, out var i) || i >= cells.Length) return null;
        var v = cells[i].Trim();
        return v.Length == 0 ? null : v;
    }

    public string Req(string column) => Opt(column) ?? throw new DomainException($"{column} is empty.");

    public decimal Dec(string column) => OptDec(column) ?? throw new DomainException($"{column} is empty.");

    public decimal? OptDec(string column)
    {
        var v = Opt(column);
        if (v is null) return null;
        return Csv.TryDecimal(v, out var d) ? d : throw new DomainException($"{column} must be a number (got “{Clip(v)}”).");
    }

    public int Int(string column) => OptInt(column) ?? throw new DomainException($"{column} is empty.");

    public int? OptInt(string column)
    {
        var v = Opt(column);
        if (v is null) return null;
        return Csv.TryInt(v, out var n) ? n : throw new DomainException($"{column} must be a whole number (got “{Clip(v)}”).");
    }

    public double? OptDouble(string column)
    {
        var v = Opt(column);
        if (v is null) return null;
        return Csv.TryDouble(v, out var d) ? d : throw new DomainException($"{column} must be a number (got “{Clip(v)}”).");
    }

    public double Double(string column) => OptDouble(column) ?? throw new DomainException($"{column} is empty.");

    /// <summary>A date (yyyy-mm-dd) or date and time; without a time zone it is read as India Standard Time.</summary>
    public DateTimeOffset Date(string column)
    {
        var v = Req(column);
        if (DateTimeOffset.TryParseExact(v, ["yyyy-MM-ddTHH:mm:sszzz", "yyyy-MM-dd HH:mm:sszzz", "yyyy-MM-ddTHH:mmzzz"], CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var withZone)) return withZone.ToUniversalTime();
        if (DateTime.TryParseExact(v, ["yyyy-MM-dd", "yyyy-MM-dd HH:mm", "yyyy-MM-ddTHH:mm", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-ddTHH:mm:ss", "dd/MM/yyyy", "dd-MM-yyyy"],
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
            return new DateTimeOffset(local, TimeSpan.FromHours(5.5)).ToUniversalTime();
        throw new DomainException($"{column} must be a date like 2026-12-31 (got “{Clip(v)}”).");
    }

    /// <summary>A list in one cell, separated by ; or |.</summary>
    public IReadOnlyList<string> List(string column) =>
        (Opt(column) ?? "").Split([';', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static string Clip(string s) => s.Length > 40 ? s[..40] + "…" : s;
}

/// <summary>Runs an import: header check, per-row validation, and an all-or-nothing save.</summary>
public static class ImportRunner
{
    public const int MaxErrors = 200;

    /// <summary>
    /// Applies <paramref name="apply"/> to each row (it returns true when the row created a record, false when it updated one).
    /// Rows that fail are reported with their spreadsheet row number (the header is row 1). Nothing is committed when any row
    /// fails or on a dry run.
    /// </summary>
    public static async Task<ImportResultDto> RunAsync(ImportDefinition def, string? text, bool dryRun, Func<ImportRow, Task<bool>> apply,
        Func<Task> commit)
    {
        if (string.IsNullOrWhiteSpace(text)) throw new DomainException("The file is empty.");
        if (text.Length > Csv.MaxBytes) throw new DomainException($"The file is larger than {Csv.MaxBytes / 1024 / 1024} MB; split it into smaller files.");
        var rows = Csv.Parse(text);
        var header = rows[0].Select(Csv.NormalizeHeader).ToArray();
        var known = def.Columns.Select(c => c.Name).ToHashSet();
        var errors = new List<ImportErrorDto>();
        var columns = new Dictionary<string, int>();
        for (var i = 0; i < header.Length; i++)
        {
            if (header[i].Length == 0) continue;
            if (!known.Contains(header[i])) errors.Add(new(1, $"Unknown column “{rows[0][i].Trim()}”. Expected: {string.Join(", ", known)}."));
            else if (!columns.TryAdd(header[i], i)) errors.Add(new(1, $"Column {header[i]} appears twice."));
        }
        foreach (var c in def.Columns.Where(c => c.Required && !columns.ContainsKey(c.Name)))
            errors.Add(new(1, $"Missing required column {c.Name}."));
        if (errors.Count > 0) return new ImportResultDto(def.Kind, dryRun, false, 0, 0, 0, errors);

        var data = rows.Select((cells, i) => (cells, number: i + 1)).Skip(1).Where(r => r.cells.Any(c => !string.IsNullOrWhiteSpace(c))).ToList();
        if (data.Count == 0) throw new DomainException("The file has a header but no rows.");
        if (data.Count > Csv.MaxRows) throw new DomainException($"At most {Csv.MaxRows:N0} rows per file; this one has {data.Count:N0}.");

        int created = 0, updated = 0;
        foreach (var (cells, number) in data)
        {
            try
            {
                if (await apply(new ImportRow(number, columns, cells))) created++;
                else updated++;
            }
            catch (Exception e) when (e is DomainException or ConflictException or NotFoundException)
            {
                if (errors.Count < MaxErrors) errors.Add(new(number, e.Message));
            }
        }
        var applied = errors.Count == 0 && !dryRun;
        if (applied) await commit();
        return new ImportResultDto(def.Kind, dryRun, applied, data.Count, created, updated, errors);
    }

    public static ImportColumnDto Col(string name, bool required, string description, string example) => new(name, required, description, example);
}
