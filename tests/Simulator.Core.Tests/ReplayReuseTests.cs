using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Simulator.Core;
using Xunit;

namespace Simulator.Core.Tests;

public sealed class ReplayReuseTests
{
    internal static readonly string[] Labels = ["union", "per-group", "legacy"];
    internal static string HistoryArchive => Environment.GetEnvironmentVariable("SIMULATOR_HISTORY_ARCHIVE")!;
    internal static string ScheduleArchive => Environment.GetEnvironmentVariable("SIMULATOR_SCHEDULE_ARCHIVE")!;
    public static bool HasArchive => !string.IsNullOrEmpty(HistoryArchive) && !string.IsNullOrEmpty(ScheduleArchive);
    private static string Small(string file) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "S02.14", file);

    [Fact]
    public void PythonWireRoundTripsAndRecovers()
    {
        S01Fixture.VerifyHashes(Small, ["small.json"]);
        using var oracle = JsonDocument.Parse(File.ReadAllBytes(Small("manifest.json")));
        Assert.Equal("0025a5d81e891234b09cf956e1665345ade254c2", oracle.RootElement.GetProperty("pythonCommit").GetString());
        using var doc = JsonDocument.Parse(File.ReadAllBytes(Small("small.json")));
        var wire = doc.RootElement.GetProperty("wire");
        var expectedBytes = Convert.FromHexString(wire.GetProperty("bytesHex").GetString()!);
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            var cache = Directory.CreateDirectory(Path.Combine(temp.FullName, "cache")).FullName;
            var inputs = Path.Combine(AppContext.BaseDirectory, "Fixtures", "S02.02");
            foreach (var file in Directory.GetFiles(inputs, "*.json"))
                File.Copy(file, Path.Combine(temp.FullName, Path.GetFileName(file)));

            var manifestPath = Path.Combine(temp.FullName, "full.json");
            var innerPath = Path.Combine(temp.FullName, "inner.json");
            var manifest = new HistoricalReplayManifest(manifestPath);
            var baseline = manifest.Load();
            var binary = Path.Combine(cache, wire.GetProperty("fileName").GetString()!);
            File.WriteAllBytes(binary, expectedBytes);
            var hit = manifest.LoadCached(cache);
            Assert.True(hit.CandleCacheHit);
            AssertHistory(baseline, hit);
            var inner = new HistoricalReplayManifest(innerPath);
            var slice = inner.LoadCached(cache);
            Assert.True(slice.CandleCacheHit);
            AssertHistory(inner.Load(), slice);
            Assert.NotEqual(baseline.Window.Trade.Length, slice.Window.Trade.Length);

            // Corrupt the magic, stored key, body and payload length independently.
            foreach (var index in new[] { 0, 8, 48, expectedBytes.Length - 1 })
            {
                var broken = expectedBytes.ToArray();
                broken[index] ^= 0x80;
                File.WriteAllBytes(binary, broken);
                var recovered = manifest.LoadCached(cache);
                Assert.False(recovered.CandleCacheHit);
                AssertHistory(baseline, recovered);
                Assert.Equal(expectedBytes, File.ReadAllBytes(binary));
            }
            File.WriteAllBytes(binary, expectedBytes[..^1]);
            Assert.False(manifest.LoadCached(cache).CandleCacheHit);
            Assert.Equal(expectedBytes, File.ReadAllBytes(binary));
            if (Environment.GetEnvironmentVariable("SIMULATOR_REUSE_WIRE_EXPORT") is { } export)
                File.Copy(binary, Path.Combine(export, Path.GetFileName(binary)), overwrite: true);

            var trade = Path.Combine(temp.FullName, "trade.json");
            var original = File.ReadAllBytes(trade);
            File.WriteAllBytes(trade, [.. original, 32]);
            Assert.Contains("SHA-256", Assert.Throws<InvalidDataException>(() => manifest.LoadCached(cache)).Message);
            File.WriteAllBytes(trade, original);

            var changed = JsonNode.Parse(File.ReadAllBytes(manifestPath))!;
            changed["market"] = JsonNode.Parse(wire.GetProperty("market").GetRawText());
            File.WriteAllText(manifestPath, changed.ToJsonString());
            var alternate = new HistoricalReplayManifest(manifestPath);
            Assert.False(alternate.LoadCached(cache).CandleCacheHit);
            Assert.True(File.Exists(Path.Combine(cache, wire.GetProperty("keyWithMetadata").GetString() + ".bin")));
            Assert.True(alternate.LoadCached(cache).CandleCacheHit);
            Assert.Equal(2, Directory.GetFiles(cache).Length);

            File.WriteAllBytes(trade, [.. original, 32]);
            var tradePages = changed["data"]!["trade"]!.AsArray();
            tradePages[1]!["sha256"] = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(trade)));
            File.WriteAllText(manifestPath, changed.ToJsonString());
            var newDigest = new HistoricalReplayManifest(manifestPath);
            Assert.False(newDigest.LoadCached(cache).CandleCacheHit);
            AssertHistory(baseline, newDigest.LoadCached(cache));
            (tradePages[0], tradePages[1]) = (tradePages[1]!.DeepClone(), tradePages[0]!.DeepClone());
            File.WriteAllText(manifestPath, changed.ToJsonString());
            var newOrder = new HistoricalReplayManifest(manifestPath);
            Assert.False(newOrder.LoadCached(cache).CandleCacheHit);
            Assert.True(newOrder.LoadCached(cache).CandleCacheHit);
            Assert.Equal(4, Directory.GetFiles(cache).Length);
            File.WriteAllBytes(trade, original);

            var blocked = manifest.LoadCached(binary);
            Assert.False(blocked.CandleCacheHit);
            AssertHistory(baseline, blocked);
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    [Fact]
    public void SyntheticBatchIsIsolatedAndMatchesPinnedPythonAfterReordering()
    {
        using var doc = JsonDocument.Parse(File.ReadAllBytes(Small("small.json")));
        var cases = doc.RootElement.GetProperty("cases").EnumerateArray().Select(row => (
            Label: row.GetProperty("name").GetString()!,
            Fixture: SignalScheduleFixture.Read(row.GetProperty("input")),
            Expected: row.GetProperty("expected").Deserialize<SignalScheduleExpectation>(SignalScheduleFixture.Json)!)).ToArray();
        var original = cases[0].Fixture;
        var prefix = original.Rows.Take(original.Rows.Length - original.Replay.Mark.Length).Select(row => row.Prices);
        var data = new HistoricalData(original.Rows, prefix.Concat(original.Replay.Mark), original.Replay.Funding,
            null, original.Replay.Instrument, original.Warm);
        var dataset = new ReplayDataset(data, original.Replay.Start, original.Replay.End);
        var jobs = cases.Select(item => Request(item.Label, item.Fixture)).ToArray();
        var candle = new ClosedIndicatorSpec(ClosedValueKind.Candle, 1);
        Assert.Same(dataset.GetSeries(candle), dataset.GetSeries(candle with { }));
        foreach (var order in new[] { jobs, jobs.Reverse().ToArray(), jobs })
        {
            var results = dataset.RunBatch(order);
            Assert.Equal(order.Select(job => job.Id), results.Select(result => result.Id));
            foreach (var actual in results)
            {
                var item = cases.Single(item => item.Label == actual.Id);
                Verify(dataset, item.Fixture, item.Expected, actual);
                var standalone = item.Fixture.Schedule().PrepareReplay(item.Fixture.Replay.Trade, item.Fixture.Replay.Mark,
                    item.Fixture.Replay.Instrument, item.Fixture.Replay.Funding);
                ReplayComparison.Verify(item.Expected.Replay.Series, ReplayEngine.RunSeries(standalone), original.Replay.Instrument, true);
            }
        }
        Assert.Equal(5, dataset.SignalCache.Count);
        Assert.Equal(5L, dataset.SignalCache.Misses);
        Assert.Equal(13L, dataset.SignalCache.Hits);
        Assert.Equal(0L, dataset.SignalCache.Evictions);

        var filter = jobs[0].Strategy.Entry.Groups[0][0];
        for (var shift = 1; shift <= 5; shift++)
        {
            var moved = filter with { Left = filter.Left with { Shift = shift } };
            dataset.Schedule(jobs[0] with { Strategy = jobs[0].Strategy with { Entry = new([[moved]]) } });
        }
        Assert.Equal(8, dataset.SignalCache.Count);
        Assert.Equal(2L, dataset.SignalCache.Evictions);
        var before = dataset.SignalCache;
        var cloned = jobs[0] with { Strategy = jobs[0].Strategy with { Entry = new([[filter with { }]]) } };
        Verify(dataset, original, cases[0].Expected, dataset.Run(cloned));
        Assert.Equal(before.Misses + 1, dataset.SignalCache.Misses);
        Assert.Equal(before.Hits + 1, dataset.SignalCache.Hits);

        var shortened = cloned with { StartMs = cloned.StartMs + PreparedReplay.MinuteMs };
        var subwindow = dataset.Run(shortened);
        Assert.Equal(original.Replay.Trade.Length - 1, subwindow.Replay.Minutes.Count);
        Assert.Throws<ArgumentOutOfRangeException>(() => dataset.Schedule(cloned with { EndMs = cloned.EndMs + 1 }));

        // Cached diagnostics retain the stage snapshot after mutation of the caller's arrays.
        var frozen = dataset.Schedule(cloned);
        cloned.Strategy.Entry.Groups[0][0] = filter with { Left = filter.Left with { Shift = 9 } };
        SignalScheduleComparison.Verify(original, cases[0].Expected, frozen);
    }

    [Fact]
    public void ReusableSourceOwnsTheVerifiedTickMinute()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "S02.07", "small.json");
        using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
        var row = doc.RootElement.EnumerateArray().Single(item => item.GetProperty("name").GetString() == "sub-ms-take-first");
        var fixture = MoneyFixture.Read(row.GetProperty("input"));
        var expected = row.GetProperty("expected").Deserialize<GridExpectation>(S01Fixture.Json)!;
        var minute = Assert.Single(fixture.TickMinutes!);
        var prior = fixture.Trade[0].StartMs - PreparedReplay.MinuteMs;
        var bars = fixture.Trade.Select(c => new HistoryBar(c, c.StartMs == minute.StartMs ? minute.Volume : 0));
        var history = new HistoricalData(
            bars.Prepend(new(fixture.Trade[0] with { StartMs = prior })),
            fixture.Mark.Prepend(fixture.Mark[0] with { StartMs = prior }),
            fixture.Funding, null, fixture.Instrument, new Dictionary<int, HistoryBar[]>());
        var dataset = new ReplayDataset(history, fixture.Start, fixture.End,
            symbol: fixture.MarketSymbol, tickBatches: [new(minute.StartMs, minute.Ticks)]);
        Array.Clear(minute.Ticks);

        for (var i = 0; i < 2; i++)
        {
            var events = new List<GridEvent>();
            var prepared = dataset.Prepare(fixture.Start, fixture.End, fixture.Signals, fixture.Options,
                fixture.Actions ?? new([], [], []));
            GridComparison.Verify(expected, ReplayEngine.RunSeries(prepared, events.Add), events,
                fixture.Instrument, fixture.Options, withSignalActions: true);
        }
    }

    [Fact(SkipUnless = nameof(HasArchive), Skip = "NEEDS_DATA: SIMULATOR_HISTORY_ARCHIVE and SIMULATOR_SCHEDULE_ARCHIVE")]
    public void HistoricalBatchAndDiskHitMatchPinnedPython()
    {
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            var manifest = new HistoricalReplayManifest(Path.Combine(HistoryArchive, "full.json"));
            Assert.Equal(14, manifest.Sources.Count);
            var cold = manifest.LoadCached(temp.FullName);
            Assert.False(cold.CandleCacheHit);
            var hit = manifest.LoadCached(temp.FullName);
            Assert.True(hit.CandleCacheHit);
            AssertHistory(cold, hit);
            var cases = Labels.Select(Read).ToArray();
            var dataset = FromHistory(manifest, hit);
            var jobs = cases.Select(item => Request(item.Label, item.Fixture)).ToArray();
            foreach (var order in new[] { jobs, jobs, jobs.Reverse().ToArray() })
            {
                foreach (var actual in dataset.RunBatch(order))
                {
                    var item = cases.Single(item => item.Label == actual.Id);
                    Verify(dataset, item.Fixture, item.Expected, actual);
                }
            }
            var single = FromHistory(manifest, cold);
            Verify(single, cases[0].Fixture, cases[0].Expected, single.Run(jobs[0]));
            Assert.True(dataset.SignalCache.Misses > 0);
            Assert.True(dataset.SignalCache.Hits > 0);
            Assert.InRange(dataset.SignalCache.Count, 1, 8);
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    internal static ReplayDataset FromHistory(HistoricalReplayManifest manifest, LoadedReplayHistory loaded) =>
        new(loaded.Data, manifest.Start, manifest.End, loaded.Window.Trade[0].Prices.StartMs);

    internal static ReplayBatchRequest Request(string name, SignalScheduleFixture fixture) =>
        new(name, fixture.Replay.Start, fixture.Replay.End, fixture.Replay.Options, fixture.Strategy, fixture.EntryOverride);

    internal static (string Label, SignalScheduleFixture Fixture, SignalScheduleExpectation Expected) Read(string label) =>
        (label, SignalScheduleFixture.Read(Path.Combine(ScheduleArchive, label + ".json")),
            SignalScheduleExpectation.Read(Path.Combine(ScheduleArchive, label + "-expected.json")));

    internal static void Verify(ReplayDataset dataset, SignalScheduleFixture fixture,
        SignalScheduleExpectation expected, ReplayBatchResult actual)
    {
        SignalScheduleComparison.Verify(fixture, expected, actual.Schedule);
        ReplayComparison.Verify(expected.Replay.Series, actual.Replay, fixture.Replay.Instrument, true);
        var trace = new List<GridEvent>();
        var traced = ReplayEngine.RunSeries(actual.Schedule.PrepareReplay(dataset), trace.Add);
        GridComparison.Verify(expected.Replay, traced, trace, fixture.Replay.Instrument, fixture.Replay.Options, withSignalActions: true);
    }

    private static void AssertHistory(LoadedReplayHistory expected, LoadedReplayHistory actual)
    {
        Assert.Equal(expected.Window.Trade, actual.Window.Trade);
        Assert.Equal(expected.Window.Mark, actual.Window.Mark);
        Assert.Equal(expected.Window.ExecutionTrade, actual.Window.ExecutionTrade);
        Assert.Equal(expected.Window.ExecutionMark, actual.Window.ExecutionMark);
        Assert.Equal(expected.Window.Coverage, actual.Window.Coverage);
        Assert.Equal(expected.Data.Instrument, actual.Data.Instrument);
        Assert.Equal(expected.Data.Funding, actual.Data.Funding);
        Assert.Equal(expected.Data.Warm.Keys, actual.Data.Warm.Keys);
        foreach (var (interval, bars) in expected.Data.Warm) Assert.Equal(bars, actual.Data.Warm[interval]);
    }
}
