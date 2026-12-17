using Simulator.Core.Tests.Fixtures;
using Simulator.Core.Tests.Replay;

namespace Simulator.Core.Tests.Benchmarks;

internal static class BenchmarkCatalog
{
    private static readonly string[] replayPhases = ["prepare", "replay", "full"];
    private static readonly string[] sides = ["LONG", "SHORT"];

    public static IEnumerable<BenchmarkScenario> All()
    {
        yield return Series("S01-Synthetic", "S01", "synthetic-input.json", "synthetic-expected.json", "");
        foreach (var side in sides)
        {
            yield return Series(side, "S02.01", "input.json", side + "-expected.json", side);
        }

        yield return BenchmarkScenario.For<HistoryTimingTests>("full", "HISTORY",
            ["read", "parse", "window", "full"],
            new BenchmarkInput(Archive("HISTORY"), ["full.json", "full-expected.json"], "hashes.json"));

        foreach (var side in sides)
        {
            yield return BenchmarkScenario.For<MoneyTimingTests>(side, "MONEY", replayPhases,
                new BenchmarkInput(Archive("MONEY"), ["full.json", $"full-{side}.json"], SourceInventory: true),
                scenarioVariable: "SIMULATOR_MONEY_SIDE");

            foreach (var mode in new[] { "full-custom", "candle-simple" })
            {
                yield return Grid($"{mode}-{side}", "GRID");
            }

            yield return Grid($"next-{side}", "SIGNAL");
            yield return Grid($"be-open-{side}", "PARTIAL");
        }

        yield return Grid("be-close-LONG", "PARTIAL", verifyOnly: true);

        foreach (var name in new[] { "take-first", "stop-first" })
        {
            yield return Grid(name, "TICK");
        }

        foreach (var name in new[] { "continuous", "split" })
        {
            yield return Pair<ClosedSeriesTimingTests>(name, "SERIES");
        }

        foreach (var name in new[] { "union", "per-group" })
        {
            yield return Pair<SignalScheduleTimingTests>(name, "SCHEDULE");
        }

        foreach (var name in new[] { "continuous-5m", "split-15m" })
        {
            yield return Single<ResearchTimingTests>(name, "RESEARCH");
        }

        foreach (var name in new[] { "synchronized", "legacy-control" })
        {
            yield return Single<ReplayStatisticsTimingTests>(name, "STATISTICS");
        }

        foreach (var name in new[] { "xrp-long", "xrp-short" })
        {
            yield return BenchmarkScenario.For<VelesTimingTests>(name, "VELES", replayPhases,
                new BenchmarkInput(Archive("VELES"), [name + "/expected.json"]));
        }

        foreach (var name in new[] { "two-days", "seven-days" })
        {
            yield return BenchmarkScenario.For<ExitResearchTimingTests>(name, "EXIT_RESEARCH", replayPhases,
                new BenchmarkInput(Archive("EXIT_RESEARCH"), [name + ".json", name + "-expected.json"]));
        }

        foreach (var name in new[] { "union", "batch" })
        {
            var labels = name == "union" ? ReplayReuseTests.Labels[..1] : ReplayReuseTests.Labels;
            var inputs = labels.SelectMany(label => new[] { label + ".json", label + "-expected.json" }).ToArray();
            yield return BenchmarkScenario.For<ReplayReuseTimingTests>(name, "REUSE", replayPhases,
                new BenchmarkInput(Archive("SCHEDULE"), inputs, SourceInventory: true), observation: "cache");
        }

        yield return BenchmarkScenario.For<ReplayReuseTimingTests>("disk", "REUSE", ["read", "hit"],
            new BenchmarkInput(Archive("HISTORY"), ["full.json", "full-expected.json"], "hashes.json"));
    }

    private static BenchmarkScenario Series(string name, string stage, string file, string expected, string side)
    {
        var directory = TestFixtures.DirectoryFor(stage);
        return new(typeof(S01TimingTests).FullName + ".MeasureSeries", name, ["prepare", "replay", "endToEnd"],
            new BenchmarkInput(directory, [file, expected]),
            new Dictionary<string, string>
            {
                ["SIMULATOR_S01_BENCHMARK"] = "1",
                ["SIMULATOR_S01_FIXTURE"] = Path.Combine(directory, file),
                ["SIMULATOR_SERIES_SIDE"] = side,
            },
            ColdExpectation: expected);
    }

    private static BenchmarkScenario Grid(string name, string archive, bool verifyOnly = false) =>
        BenchmarkScenario.For<GridTimingTests>(name, "GRID", verifyOnly ? [] : replayPhases,
            new BenchmarkInput(Archive(archive), [name + ".json", name + "-expected.json"], SourceInventory: true),
            archiveVariable: Archive("GRID"), verifyOpenRemainder: verifyOnly);

    private static BenchmarkScenario Pair<T>(string name, string prefix) =>
        BenchmarkScenario.For<T>(name, prefix, replayPhases,
            new BenchmarkInput(Archive(prefix), [name + ".json", name + "-expected.json"], SourceInventory: true));

    private static BenchmarkScenario Single<T>(string name, string prefix) =>
        BenchmarkScenario.For<T>(name, prefix, replayPhases,
            new BenchmarkInput(Archive(prefix), [name + ".json"], SourceInventory: true));

    private static string Archive(string prefix) => $"SIMULATOR_{prefix}_ARCHIVE";
}
