using System.Text.Json;
using System.Xml.Linq;
using Simulator.Core.Tests.Application;
using Simulator.Core.Tests.Benchmarks;
using Xunit;

namespace Simulator.Core.Tests.Archive;

public sealed class ArchiveRunReportTests
{
    private static readonly string assembly = typeof(ArchiveRunReportTests).Assembly.Location;

    [Fact]
    public void FrozenRegistryHasExactlyOneCurrentIdentityPerMethodAndVariant()
    {
        var mapping = ArchiveProfileCases.RegistryCases;
        Assert.Equal(32, mapping.Count);
        Assert.True(mapping.Values.ToHashSet().SetEquals(ArchiveProfileCases.All));
        foreach (var (original, current) in mapping)
        {
            Assert.Equal(original.Variant, current.Variant);
            Assert.Equal(original.Test.Split('.')[3..], current.Test.Split('.')[4..]);
            Assert.DoesNotContain(original, ArchiveProfileCases.All);
        }
    }

    [Fact]
    public void AcceptsExactlyTheApprovedCases()
    {
        var results = ArchiveRunReport.VerifyStrict(FullReport(), 0, assembly, ArchiveProfileCases.All);
        Assert.Equal(32, results.Count);
        Assert.All(results, row => Assert.Equal("Pass", row.Result));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("extra")]
    [InlineData("duplicate")]
    [InlineData("fail")]
    [InlineData("skip")]
    [InlineData("substitution")]
    [InlineData("variant-in-later-argument")]
    [InlineData("runner-failure")]
    public void RejectsIncompleteOrUnsuccessfulRuns(string failure)
    {
        var report = FullReport();
        var rows = report.Descendants("test").ToArray();
        var first = rows[0];
        var exitCode = 0;
        switch (failure)
        {
            case "missing":
                first.Remove();
                break;
            case "extra":
                var extra = new XElement(first);
                extra.SetAttributeValue("name", "Simulator.Core.Tests.Other.Extra");
                first.Parent!.Add(extra);
                break;
            case "duplicate":
                first.Parent!.Add(new XElement(first));
                break;
            case "fail":
                first.SetAttributeValue("result", "Fail");
                break;
            case "skip":
                first.SetAttributeValue("result", "Skip");
                break;
            case "substitution":
                first.ReplaceWith(Row(new("Simulator.OtherTests.Replay", null)));
                Assert.Equal(32, report.Descendants("test").Count());
                break;
            case "variant-in-later-argument":
                var variant = ArchiveProfileCases.All.First(id => id.Variant is not null);
                var row = rows.Single(candidate => ((string?)candidate.Attribute("name"))?.StartsWith(
                    $"{variant.Test}(id: \"{variant.Variant}\"", StringComparison.Ordinal) == true);
                row.SetAttributeValue("name", $"{variant.Test}(id: \"unexpected\", note: \"{variant.Variant}\")");
                Assert.Equal(32, report.Descendants("test").Count());
                break;
            case "runner-failure":
                exitCode = 2;
                break;
        }

        Assert.Throws<InvalidDataException>(() => ArchiveRunReport.VerifyStrict(report, exitCode, assembly, ArchiveProfileCases.All));
    }

    [Theory]
    [InlineData("Pass")]
    [InlineData("Fail")]
    [InlineData("Skip")]
    [InlineData("NotRun")]
    public void IndependentResultCanBeReportedAlongsideSuccessfulArchive(string status)
    {
        var directory = Directory.CreateTempSubdirectory("archive-on-demand-");
        try
        {
            const string hash = "test-assembly-hash";
            var scenario = BenchmarkCatalog.All().First();
            var benchmarks = Path.Combine(directory.FullName, "benchmarks.json");
            File.WriteAllText(benchmarks, JsonSerializer.Serialize(new
            {
                assemblySha256 = hash,
                unit = "ms",
                configuration = "Release",
                results = new[]
                {
                    new
                    {
                        id = scenario.Id,
                        method = scenario.Method,
                        verified = true,
                        timings = scenario.Phases.Select(phase => new { phase, samples = 5, iterationsPerBatch = 4, minMs = 1, medianMs = 2, maxMs = 3 }),
                    },
                },
            }));
            var bybit = Path.Combine(directory.FullName, "bybit.xml");
            XElement[] bybitRows = status == "NotRun" ? [] : [Row(new("Simulator.Core.Tests.Application.BybitBacktestTests.PublicBybitBacktest", null), status)];
            Document(bybitRows).Save(bybit);

            var archive = ArchiveRunReport.VerifyStrict(FullReport(), 0, assembly, ArchiveProfileCases.All);
            var onDemand = JsonSerializer.SerializeToElement(ArchiveOnDemandReport.Read(benchmarks, bybit, hash, assembly));

            Assert.Equal(32, archive.Count);
            var benchmarkSummary = onDemand.GetProperty("Benchmarks");
            Assert.Equal(1, benchmarkSummary.GetProperty("passed").GetInt32());
            Assert.Equal(10, benchmarkSummary.GetProperty("not_run").GetInt32());
            var bybitSummary = onDemand.GetProperty("BybitNetwork");
            Assert.Equal(status, bybitSummary.GetProperty("results")[0].GetProperty("Result").GetString());
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void IncompleteMeasurementsAndForeignXmlAreUnverified()
    {
        var directory = Directory.CreateTempSubdirectory("archive-invalid-evidence-");
        try
        {
            const string hash = "test-assembly-hash";
            var scenario = BenchmarkCatalog.All().First();
            var benchmarks = Path.Combine(directory.FullName, "benchmarks.json");
            File.WriteAllText(benchmarks, JsonSerializer.Serialize(new
            {
                assemblySha256 = hash,
                unit = "ms",
                configuration = "Release",
                results = new[]
                {
                    new
                    {
                        id = scenario.Id,
                        method = scenario.Method,
                        verified = true,
                        timings = scenario.Phases.Select(phase => new { phase }),
                    },
                },
            }));
            var bybit = Path.Combine(directory.FullName, "bybit.xml");
            new XElement("unexpected", Row(new("Simulator.Core.Tests.Application.BybitBacktestTests.PublicBybitBacktest", null))).Save(bybit);

            var report = JsonSerializer.SerializeToElement(ArchiveOnDemandReport.Read(benchmarks, bybit, hash, assembly));

            Assert.Equal("UNVERIFIED", report.GetProperty("Benchmarks").GetProperty("status").GetString());
            Assert.Equal("UNVERIFIED", report.GetProperty("BybitNetwork").GetProperty("status").GetString());
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static XDocument FullReport() => Document(ArchiveProfileCases.All.Select(id => Row(id)));

    private static XDocument Document(IEnumerable<XElement> rows) => new(
        new XElement("assemblies", new XElement("assembly", new XAttribute("name", assembly),
            new XElement("collection", rows))));

    private static XElement Row(ArchiveCaseId id, string status = "Pass")
    {
        var method = id.Test.LastIndexOf('.');
        var name = id.Variant is null ? id.Test : $"{id.Test}(id: {JsonSerializer.Serialize(id.Variant)})";
        return new("test", new XAttribute("type", id.Test[..method]),
            new XAttribute("method", id.Test[(method + 1)..]), new XAttribute("name", name), new XAttribute("result", status));
    }
}
