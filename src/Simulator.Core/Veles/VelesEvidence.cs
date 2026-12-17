using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.VisualBasic.FileIO;

namespace Simulator.Core.Veles;

public sealed record VelesSummary(string Url, JsonElement PlatformResults);
public sealed record VelesJournalRow(DateTimeOffset EntryMsk, DateTimeOffset? FirstFillMsk, DateTimeOffset ExitMsk,
    string Reason, string Grid, string? DisplayedNet);

public static class VelesEvidence
{
    private static readonly TimeSpan Moscow = TimeSpan.FromHours(3);
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public static string ReadVerified(string path, string expectedSha256)
    {
        var bytes = File.ReadAllBytes(path);
        if (!string.Equals(Convert.ToHexString(SHA256.HashData(bytes)), expectedSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"Veles evidence SHA-256 mismatch: {Path.GetFileName(path)}.");
        }

        return Utf8.GetString(bytes);
    }

    public static VelesSummary ReadSummary(string source)
    {
        using var json = JsonDocument.Parse(source);
        var root = json.RootElement;
        return new(root.GetProperty("url").GetString() ?? throw new InvalidDataException("Missing Veles reference URL."),
            root.GetProperty("platform_results").Clone());
    }

    public static string ReadVerifiedJournal(string path, string sha256)
    {
        var csv = ReadVerified(path, sha256);
        using var reader = OpenJournal(csv);
        var header = reader.ReadFields();
        string[] required = ["entry_msk", "exit_msk", "reason", "net_usdt", "grid"];
        if (header is null || !required.All(field => header.Contains(field, StringComparer.Ordinal)))
        {
            throw new InvalidDataException($"{path}: Veles journal header requires {string.Join(", ", required)}.");
        }

        return csv;
    }

    public static IReadOnlyList<VelesJournalRow> ReadJournal(string csv)
    {
        using var reader = OpenJournal(csv);
        var header = reader.ReadFields();
        if (header is null)
        {
            return [];
        }

        var indices = header.Select((name, index) => (name, index))
            .GroupBy(column => column.name, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.Last().index);
        var rows = new List<VelesJournalRow>();
        while (reader.ReadFields() is { } row)
        {
            string Field(string name) => indices.TryGetValue(name, out var index) && index < row.Length
                ? row[index] : throw new InvalidDataException($"Missing Veles journal field: {name}.");
            var fill = indices.TryGetValue("entry_fill_msk", out var fillIndex) && fillIndex < row.Length
                ? row[fillIndex].Trim() : "";
            var grid = Field("grid");
            var net = Field("net_usdt").Trim();
            rows.Add(new(ParseMoscow(Field("entry_msk")), fill.Length == 0 ? null : ParseMoscow(fill),
                ParseMoscow(Field("exit_msk")), Field("reason"), grid,
                net is "" or "-" or "–" or "—" ? null : net));
        }
        return rows.AsReadOnly();
    }

    private static TextFieldParser OpenJournal(string csv)
    {
        var reader = new TextFieldParser(new StringReader(csv)) { TrimWhiteSpace = false, HasFieldsEnclosedInQuotes = true };
        reader.SetDelimiters(",");
        return reader;
    }

    private static DateTimeOffset ParseMoscow(string value) =>
        new(DateTime.ParseExact(value, "d.M.yyyy H:m", CultureInfo.InvariantCulture), Moscow);
}
