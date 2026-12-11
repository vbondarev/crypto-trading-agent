using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace Simulator.Core.Tests;

internal static class ArchiveOnDemandReport
{
    private const string BybitTest = "Simulator.Core.Tests.BybitBacktestTests.PublicBybitBacktest";

    public static object Read(string? benchmarkJson, string? bybitXml, string assemblyHash)
    {
        var catalog = BenchmarkCatalog.All().ToDictionary(item => item.Id, StringComparer.Ordinal);
        var methods = catalog.Values.Select(item => item.Method).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        return new
        {
            Benchmarks = ReadSource(benchmarkJson, methods, path => ReadBenchmarks(path, catalog, assemblyHash)),
            BybitNetwork = ReadSource(bybitXml, [BybitTest], ReadBybit),
        };
    }

    internal static object Summary(IEnumerable<ArchiveTestResult> rows, string? source = null)
    {
        var results = rows.ToArray();
        return new
        {
            source,
            total = results.Length,
            passed = results.Count(row => row.Result == "Pass"),
            failed = results.Count(row => row.Result == "Fail"),
            skipped = results.Count(row => row.Result == "Skip"),
            not_run = results.Count(row => row.Result == "NotRun"),
            results,
        };
    }

    private static object ReadSource(string? source, string[] expected, Func<string, Dictionary<string, string>> read)
    {
        try
        {
            var observed = source is null ? new Dictionary<string, string>() : read(source);
            return Summary(expected.Select(method => new ArchiveTestResult(method, null,
                observed.GetValueOrDefault(method, "NotRun"))), source);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or
                                       XmlException or KeyNotFoundException or InvalidOperationException or ArgumentException)
        {
            return new { source, status = "UNVERIFIED", reason = error.Message };
        }
    }

    private static Dictionary<string, string> ReadBenchmarks(string path, IReadOnlyDictionary<string, BenchmarkScenario> catalog,
        string assemblyHash)
    {
        var report = BenchmarkInput.ReadJson(path);
        if (!assemblyHash.Equals(report.GetProperty("assemblySha256").GetString(), StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("Отчёт замеров относится к другой сборке.");
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var results = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var row in report.GetProperty("results").EnumerateArray())
        {
            var id = row.GetProperty("id").GetString();
            var method = row.GetProperty("method").GetString();
            if (id is null || !seen.Add(id) || !catalog.TryGetValue(id, out var scenario) || scenario.Method != method ||
                !row.GetProperty("verified").GetBoolean())
            {
                throw new InvalidDataException($"Не подтверждена запись замеров {id}.");
            }

            var phases = row.GetProperty("timings").EnumerateArray().Select(timing => timing.GetProperty("phase").GetString()).ToArray();
            if (!phases.SequenceEqual(scenario.Phases))
            {
                throw new InvalidDataException($"Неполный отчёт о фазах замеров {id}.");
            }

            if (phases.Length > 0)
            {
                results[scenario.Method] = "Pass";
            }
        }

        return results;
    }

    private static Dictionary<string, string> ReadBybit(string path)
    {
        var rows = XDocument.Load(path).Descendants("test").Where(row => ArchiveRunReport.Method(row) == BybitTest).ToArray();
        if (rows.Length == 0)
        {
            return [];
        }

        var result = (string?)rows[0].Attribute("result");
        if (rows.Length != 1 || result is not ("Pass" or "Fail" or "Skip" or "NotRun"))
        {
            throw new InvalidDataException("Неоднозначный результат сетевой проверки Bybit.");
        }

        return new() { [BybitTest] = result };
    }
}
