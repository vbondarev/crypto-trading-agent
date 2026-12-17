using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Simulator.Application.Research;
using Simulator.Application.Storage;
using Simulator.Core.Exits;
using Simulator.Core.Tests.Fixtures;
using Simulator.Core.Tests.Replay;
using Simulator.Core.Tests.Veles;
using Xunit;

namespace Simulator.Core.Tests.Application;

public sealed class ExitResearchServiceTests : IDisposable
{
    private static string? Source => Environment.GetEnvironmentVariable("SIMULATOR_EXIT_RESEARCH_SOURCE");
    private static string? Frozen => Environment.GetEnvironmentVariable("SIMULATOR_EXIT_RESEARCH_ARCHIVE");
    private readonly DirectoryInfo scratch = Directory.CreateTempSubdirectory("simulator-exits-");

    public static bool HasAnnualInputs => !string.IsNullOrWhiteSpace(Source) && !string.IsNullOrWhiteSpace(Frozen);

    [Theory]
    [InlineData("shared-reference-stop")]
    [InlineData("cutoff-censored")]
    public void FixedControlsSaveVerifiedResearch(string label)
    {
        var scenario = TestFixtures.Case(TestFixtures.DirectoryFor("S02.13"), label, id: "label", nested: true);
        var input = scenario.GetProperty("input");
        var fixture = ExitResearchFixture.Read(input);
        var (history, csv) = PrepareSynthetic(input);
        var service = new ExitResearchService();
        var loaded = service.Load(history, csv);
        var entries = loaded.ReadEntrySignals(fixture.Entries.EntryId, fixture.Entries.Times.Count);
        var output = Path.Combine(scratch.FullName, "output");
        FixedExitComparison Run(FrozenEntrySignals verified) => service.CompareFixed(loaded, verified, fixture.FixedEngine!,
            fixture.FixedTargets![0], fixture.FixedTargets[1], fixture.Horizon, fixture.Strong, output);

        Assert.Throws<InvalidDataException>(() => Run(entries with { Sha256 = new string('0', 64) }));
        Assert.False(Directory.Exists(output));
        var result = Run(entries);
        ExitResearchComparison.VerifyFixed(label, scenario.GetProperty("expected"), result);
        using var summary = ReadReport(output, "results.json");
        Assert.Equal(history.Sha256, summary.RootElement.GetProperty("manifest_sha256").GetString());
        Assert.Equal(csv.Sha256, summary.RootElement.GetProperty("signals_sha256").GetString());
        using var trades = ReadReport(output, "trades.json");
        Assert.Equal(result.Near.Trades.Count, trades.RootElement.GetProperty("near").GetArrayLength());
        Assert.Equal(result.Far.Trades.Count, trades.RootElement.GetProperty("far").GetArrayLength());
        using var equity = ReadReport(output, "equity.json");
        Assert.Equal(result.Near.EquityCurve.Count, equity.RootElement.GetProperty("near").GetArrayLength());
        Assert.Equal(result.Far.EquityCurve.Count, equity.RootElement.GetProperty("far").GetArrayLength());
        var original = File.ReadAllBytes(Path.Combine(output, "results.json"));
        Assert.Throws<IOException>(() => Run(entries));
        Assert.Equal(original, File.ReadAllBytes(Path.Combine(output, "results.json")));

        Assert.Throws<FileNotFoundException>(() => service.Load(history, csv with { Path = csv.Path + ".missing" }));
        File.AppendAllText(csv.Path, "changed");
        Assert.Throws<InvalidDataException>(() => service.Load(history, csv));
        var source = Path.Combine(scratch.FullName, "trade.json");
        File.AppendAllText(source, " ");
        Assert.Contains("SHA-256", Assert.Throws<InvalidDataException>(() => service.Load(history, csv with
        {
            Sha256 = VelesFixture.Hash(csv.Path),
        })).Message, StringComparison.Ordinal);
    }

    [Fact(SkipUnless = nameof(HasAnnualInputs), Skip = "NEEDS_DATA: SIMULATOR_EXIT_RESEARCH_SOURCE and SIMULATOR_EXIT_RESEARCH_ARCHIVE")]
    [Trait("Profile", "Archive")]
    public void AnnualSolUsdtMatrixUsesVerifiedOriginalInputs()
    {
        var manifest = ReadSource("exit-retention/bybit/manifest.json", "33b6eebdd6045400a3e83180d154a7a2366015318f843d88518a0502e4857f41");
        var plan = ReadSource("annual-exit-matrix/plan.json", "cfad1021a2bf653210fc9af837a9168ab48dd03fdd3912f1f0523bf702849a18");
        var csv = new VerifiedResearchFile(Path.Combine(Source!, "simulator-reference/entry-signals.csv"),
            "8aa07667314556947d9fc59635f8daeb4166a606ca022552c97581c02fb24f79");
        Assert.Equal("0e60ef95194f14920f599948c29b3b2786941efc9e0c5f0f9e8988de38fb1d2f", plan["warm"]!["60"]!["sha256"]!.GetValue<string>());
        var archive = manifest["data"]!;
        archive["warm"] = plan["warm"]!.DeepClone();
        var sourceDirectory = Path.Combine(Source!, "exit-retention/bybit");
        void Relocate(JsonNode item) => item["path"] = Path.GetFullPath(item["path"]!.GetValue<string>(), sourceDirectory);
        Relocate(archive["instrument"]!);
        foreach (var kind in new[] { "trade", "mark", "funding" })
        {
            foreach (var item in archive[kind]!.AsArray())
            {
                Relocate(item!);
            }
        }
        foreach (var entry in archive["warm"]!.AsObject())
        {
            Relocate(entry.Value!);
        }

        var pairs = plan["pairs"]!.AsArray();
        while (pairs.Count > 1)
        {
            pairs.RemoveAt(1);
        }

        var service = new ExitResearchService();
        var inputs = service.Load(Write("manifest.json", manifest.ToJsonString()), csv);
        var typedPlan = ExitResearchFixture.ReadMatrixPlan(JsonSerializer.SerializeToElement(plan), inputs.ReadEntrySignals);
        var output = Environment.GetEnvironmentVariable("SIMULATOR_EXIT_RESEARCH_REPORT") ?? Path.Combine(scratch.FullName, "annual");
        var result = service.RunMatrix(inputs, typedPlan, output);
        Assert.Equal(257, Assert.Single(typedPlan.Pairs).Entries.Times.Count);
        Assert.Equal(525600, (result.EndMs - result.StartMs) / 60_000);
        Assert.Equal(1095, result.FundingRecords);
        ExitResearchComparison.VerifyMatrix("annual", TestFixtures.ReadVerified(Frozen!, "annual-expected.json"), result);
        var pair = Assert.Single(result.Pairs);
        Assert.Equal("own-35-65/regular", pair.SelectedOnTraining);
        Assert.Equal(("REJECTED", "nonpositive_net"), (pair.Validation.Status, pair.Validation.Reason));
        using var summary = ReadReport(output, "results.json");
        Assert.Equal(1060, summary.RootElement.GetProperty("inputs_sha256").EnumerateObject().Count());
        Assert.Equal(csv.Sha256, summary.RootElement.GetProperty("signals_sha256").GetString());
        using var matrix = ReadReport(output, "matrix.json");
        Assert.Equal(result.Matrix.Count, matrix.RootElement.GetArrayLength());
        using var trades = ReadReport(output, "trades.json");
        Assert.Equal(result.Trades.Count, trades.RootElement.GetArrayLength());
    }

    public void Dispose() => scratch.Delete(recursive: true);

    private (VerifiedResearchFile History, VerifiedResearchFile Csv) PrepareSynthetic(JsonElement input)
    {
        JsonObject Spec(string name, object rows)
        {
            var file = Write(name, JsonSerializer.Serialize(rows));
            return new() { ["path"] = name, ["sha256"] = file.Sha256 };
        }

        const string symbol = "TESTUSDT";
        var instrument = JsonNode.Parse(input.GetProperty("instrument").GetRawText())!;
        instrument["symbol"] = symbol;
        instrument["contractType"] = "LinearPerpetual";
        instrument["settleCoin"] = "USDT";
        var start = input.GetProperty("start").GetInt64();
        var end = input.GetProperty("end").GetInt64();
        JsonArray Bars(string key)
        {
            var bars = JsonNode.Parse(input.GetProperty(key).GetRawText())!.AsArray();
            var first = bars[0]!.DeepClone();
            first[0] = start - 60_000;
            if (bars[0]![0]!.GetValue<long>() == start)
            {
                bars.Insert(0, first);
            }

            return bars;
        }

        var funding = input.GetProperty("funding").EnumerateObject().Select(rate => new
        {
            symbol,
            fundingRateTimestamp = long.Parse(rate.Name, CultureInfo.InvariantCulture),
            fundingRate = rate.Value.GetDouble(),
        }).ToArray();
        var manifest = JsonSerializer.Serialize(new
        {
            market = new { symbol, contractType = "LinearPerpetual", settleCoin = "USDT" },
            period = new { start_ms = start, end_ms = end },
            data = new
            {
                instrument = Spec("instrument.json", new[] { instrument }),
                source_interval_minutes = 1,
                trade = new[] { Spec("trade.json", Bars("rows")) },
                mark = new[] { Spec("mark.json", Bars("marks")) },
                funding = new[] { Spec("funding.json", funding) },
                warm = new JsonObject(),
            },
        });
        return (Write("manifest.json", manifest), Write("signals.csv", input.GetProperty("signalsCsv").GetString()!));
    }

    private static JsonNode ReadSource(string relative, string sha256)
    {
        var path = Path.Combine(Source!, relative);
        Assert.Equal(sha256, VelesFixture.Hash(path));
        return JsonNode.Parse(File.ReadAllText(path))!;
    }

    private VerifiedResearchFile Write(string name, string content)
    {
        var path = Path.Combine(scratch.FullName, name);
        File.WriteAllText(path, content);
        return new(path, VelesFixture.Hash(path));
    }

    private static JsonDocument ReadReport(string output, string name) =>
        JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, name)));
}
