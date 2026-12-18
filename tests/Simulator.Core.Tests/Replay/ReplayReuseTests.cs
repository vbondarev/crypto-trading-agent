using System.Security.Cryptography;
using System.Text.Json;
using Simulator.Core.History;
using Simulator.Core.Indicators;
using Simulator.Core.Replay;
using Simulator.Core.Signals;
using Simulator.Core.Tests.Fixtures;
using Simulator.Core.Tests.Signals;
using Xunit;

namespace Simulator.Core.Tests.Replay;

public sealed class ReplayReuseTests
{
    internal static readonly string[] Labels = ["union", "per-group", "legacy"];
    internal static string HistoryArchive => Environment.GetEnvironmentVariable("SIMULATOR_HISTORY_ARCHIVE")!;
    internal static string ScheduleArchive => Environment.GetEnvironmentVariable("SIMULATOR_SCHEDULE_ARCHIVE")!;
    public static bool HasArchive => !string.IsNullOrEmpty(HistoryArchive) && !string.IsNullOrEmpty(ScheduleArchive);

    [Fact]
    public void SyntheticBatchIsIsolatedAndMatchesPinnedReferenceAfterReordering()
    {
        var (dataset, cases, jobs) = SyntheticBatch();
        foreach (var order in new[] { jobs, jobs.Reverse().ToArray(), jobs })
        {
            var results = dataset.RunBatch(order);
            Assert.Equal(order.Select(job => job.Id), results.Select(result => result.Id));
            foreach (var actual in results)
            {
                var item = cases.Single(item => item.Label == actual.Id);
                VerifyResult(item.Fixture, item.Expected, actual);
            }
        }
        foreach (var item in cases)
        {
            VerifyTrace(dataset, item.Fixture, item.Expected, dataset.Schedule(Request(item.Label, item.Fixture)));
            var input = item.Fixture.Replay;
            var standalone = item.Fixture.Schedule().PrepareReplay(input.Trade, input.Mark, input.Instrument, input.Funding);
            GridComparison.VerifyResult(item.Expected.Replay.Series, ReplayEngine.RunSeries(standalone), input.Instrument,
                input.Options, withSignalActions: true);
        }
    }

    [Fact]
    public void SignalCacheReusesSeriesAndEvictsLeastRecentlyUsedStage()
    {
        var (dataset, cases, jobs) = SyntheticBatch();
        var candle = new ClosedIndicatorSpec(ClosedValueKind.Candle, 1);
        Assert.Same(dataset.GetSeries(candle), dataset.GetSeries(candle with { }));
        foreach (var job in jobs.Concat(jobs.Reverse()).Concat(jobs))
        {
            dataset.Schedule(job);
        }

        Assert.Equal(new SignalCacheStatistics(5, 13, 5, 0), dataset.SignalCache);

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
        VerifyResult(cases[0].Fixture, cases[0].Expected, dataset.Run(cloned));
        Assert.Equal(before.Misses + 1, dataset.SignalCache.Misses);
        Assert.Equal(before.Hits + 1, dataset.SignalCache.Hits);
    }

    [Fact]
    public void SubwindowAndCallerArrayChangesKeepPreparedDiagnosticsIsolated()
    {
        var (dataset, cases, jobs) = SyntheticBatch();
        var original = jobs[0];
        var shortened = original with { StartMs = original.StartMs + PreparedReplay.MinuteMs };
        var subwindow = dataset.Run(shortened);
        Assert.Equal(cases[0].Fixture.Replay.Trade.Length - 1, subwindow.Replay.Minutes.Count);
        Assert.Throws<ArgumentOutOfRangeException>(() => dataset.Schedule(original with { EndMs = original.EndMs + 1 }));

        var frozen = dataset.Schedule(original);
        var filter = original.Strategy.Entry.Groups[0][0];
        original.Strategy.Entry.Groups[0][0] = filter with { Left = filter.Left with { Shift = 9 } };
        SignalScheduleComparison.Verify(cases[0].Fixture, cases[0].Expected, frozen);
    }

    private static (ReplayDataset Dataset, BatchCase[] Cases, ReplayBatchRequest[] Jobs) SyntheticBatch()
    {
        var cases = TestFixtures.Read(TestFixtures.DirectoryFor("S02.14"), "small.json").GetProperty("cases")
            .EnumerateArray().Select(row => new BatchCase(row.GetProperty("name").GetString()!,
                SignalScheduleFixture.Read(row.GetProperty("input")),
                row.GetProperty("expected").Deserialize<SignalScheduleExpectation>(SignalScheduleFixture.Json)!)).ToArray();
        var original = cases[0].Fixture;
        var prefix = original.Rows.Take(original.Rows.Length - original.Replay.Mark.Length).Select(row => row.Prices);
        var data = new HistoricalData(original.Rows, prefix.Concat(original.Replay.Mark), original.Replay.Funding,
            null, original.Replay.Instrument, original.Warm);
        return (new(data, original.Replay.Start, original.Replay.End),
            cases, cases.Select(item => Request(item.Label, item.Fixture)).ToArray());
    }

    private sealed record BatchCase(string Label, SignalScheduleFixture Fixture, SignalScheduleExpectation Expected);

    [Fact]
    public void StageCacheUsesTheEffectiveClockAndGroupOrder()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "S02.02", "full.json");
        var manifest = new HistoricalReplayManifest(path);
        var dataset = FromHistory(manifest, manifest.Load());
        var left = new SignalOperand(new(ClosedValueKind.Candle, 1));
        var right = new SignalOperand(new(ClosedValueKind.Constant) { Constant = 100 });
        var filter = new SignalCondition(left, SignalOperator.GreaterThan, right);
        var inverse = filter with { Operator = SignalOperator.LessThan };
        SignalGroupClock Clock(int interval) => new(SignalGroupClockMode.FixedCloses, [interval]);
        var entry = new SignalStageRules([[filter], [inverse]], [Clock(1), Clock(2)]);
        var strategy = new SignalStrategy(SignalScheduleMode.PerGroup, entry) { Exit = entry, LegacyTriggerMinutes = 1 };
        var original = new ReplayBatchRequest("legacy", manifest.Start, manifest.End, new(100, 1, 0, 0, .1),
            strategy, SignalScheduleMode.LegacyTriggerOnly);
        var alternate = strategy with { Entry = entry with { Clocks = [Clock(2), Clock(1)] } };

        ScheduledSignalStage Stage(ReplayBatchRequest job) => dataset.Schedule(job).Stages[ReplaySignalStage.Entry];

        var legacy = Stage(original);
        Assert.Same(legacy, Stage(original with { Strategy = alternate }));
        var perGroup = original with { EntryOverride = null };
        var first = Stage(perGroup);
        var second = Stage(perGroup with { Strategy = alternate });
        Assert.NotSame(first, second);
        Assert.NotEqual(first.Events.ToArray(), second.Events.ToArray());

        var reordered = strategy with { Entry = entry with { Groups = [[inverse], [filter]] } };
        Assert.NotSame(legacy, Stage(original with { Strategy = reordered }));
    }

    [Fact]
    public void ManifestKeepsInstrumentScaleOnBothLoadPaths()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "S02.04", "small.json");
        using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
        var row = doc.RootElement.EnumerateArray().Single(item => item.GetProperty("name").GetString() == "scale-3-11.742");
        var fixture = MoneyFixture.Read(row.GetProperty("input"));
        var expected = row.GetProperty("expected").Deserialize<GridExpectation>(S01Fixture.Json)!;
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            object Source(string name, object value)
            {
                var bytes = JsonSerializer.SerializeToUtf8Bytes(value);
                File.WriteAllBytes(Path.Combine(temp.FullName, name), bytes);
                return new { path = name, sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes)) };
            }

            var market = new { symbol = "TESTUSDT", contractType = "LinearPerpetual", settleCoin = "USDT" };
            var instrument = Source("instrument.json", new[]
            {
                new
                {
                    market.symbol, market.contractType, market.settleCoin,
                    priceScale = "3",
                    priceFilter = new { tickSize = fixture.Instrument.PriceTick },
                    lotSizeFilter = new
                    {
                        qtyStep = fixture.Instrument.QuantityStep, minOrderQty = fixture.Instrument.MinimumQuantity,
                        minNotionalValue = fixture.Instrument.MinimumNotional,
                    },
                },
            });
            var prior = fixture.Start - PreparedReplay.MinuteMs;
            object[] TradeRow(Candle bar) => [bar.StartMs, bar.Open, bar.High, bar.Low, bar.Close, 0, 0];
            object[] MarkRow(Candle bar) => [bar.StartMs, bar.Open, bar.High, bar.Low, bar.Close];
            var trade = fixture.Trade.Prepend(fixture.Trade[0] with { StartMs = prior });
            var mark = fixture.Mark.Prepend(fixture.Mark[0] with { StartMs = prior });
            Source("full.json", new
            {
                market,
                period = new { start_ms = fixture.Start, end_ms = fixture.End },
                data = new
                {
                    source_interval_minutes = 1, instrument,
                    trade = new[] { Source("trade.json", trade.Select(TradeRow)) },
                    mark = new[] { Source("mark.json", mark.Select(MarkRow)) },
                    funding = Array.Empty<object>(), warm = new { },
                },
            });
            var manifest = new HistoricalReplayManifest(Path.Combine(temp.FullName, "full.json"));
            foreach (var hit in new[] { false, true })
            {
                var loaded = manifest.LoadCached();
                Assert.Equal(hit, loaded.CandleCacheHit);
                Assert.Equal(fixture.Instrument, loaded.Data.Instrument);
                var dataset = FromHistory(manifest, loaded);
                var events = new List<GridEvent>();
                var prepared = dataset.Prepare(fixture.Start, fixture.End, fixture.Signals, fixture.Options, new([], [], []));
                var result = ReplayEngine.RunSeries(prepared, events.Add);
                GridComparison.Verify(expected, result, events, fixture.Instrument, fixture.Options);
                Assert.Equal(0, result.PullUpCancellations);
            }
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    [Fact]
    public void CompleteLongerIntervalOutsideWindowRemainsUnavailableAtTheCutoff()
    {
        var manifest = new HistoricalReplayManifest(Path.Combine(AppContext.BaseDirectory, "Fixtures", "S02.02", "full.json"));
        var history = manifest.Load().Data;
        const long start = PreparedReplay.MinuteMs;
        const long end = 2 * PreparedReplay.MinuteMs;
        var dataset = new ReplayDataset(history, start, end);
        var spec = new ClosedIndicatorSpec(ClosedValueKind.Candle, 3);
        var rule = new SignalStageRules([[new(new(spec), SignalOperator.GreaterThan,
            new(new(ClosedValueKind.Constant) { Constant = 0 }))]]);
        var strategy = new SignalStrategy(SignalScheduleMode.UnionCloses, rule) { Exit = rule };
        var job = new ReplayBatchRequest("before-3m-close", start, end, new(100, 1, 0, 0, .1), strategy);
        var result = dataset.Run(job);
        var entry = result.Schedule.Stages[ReplaySignalStage.Entry];
        Assert.Null(dataset.GetSeries(spec).ValueAt(end));
        Assert.Empty(entry.Events);
        Assert.Equal("INCOMPLETE", entry.Coverage.Status);
        Assert.Equal(0, Assert.Single(entry.Coverage.Groups).Checked);
        Assert.Empty(result.Replay.Signals);
        Assert.Single(result.Replay.Minutes);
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
    [Trait("Profile", "Archive")]
    public void HistoricalBatchAndDiskHitMatchPinnedReference()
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
            var traced = new HashSet<string>(StringComparer.Ordinal);
            foreach (var order in new[] { jobs, jobs, jobs.Reverse().ToArray() })
            {
                foreach (var actual in dataset.RunBatch(order))
                {
                    var item = cases.Single(item => item.Label == actual.Id);
                    VerifyResult(item.Fixture, item.Expected, actual);
                    if (traced.Add(item.Label))
                    {
                        VerifyTrace(dataset, item.Fixture, item.Expected, actual.Schedule);
                    }
                }
            }
            var single = FromHistory(manifest, cold);
            VerifyResult(cases[0].Fixture, cases[0].Expected, single.Run(jobs[0]));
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
        VerifyResult(fixture, expected, actual);
        VerifyTrace(dataset, fixture, expected, actual.Schedule);
    }

    private static void VerifyResult(SignalScheduleFixture fixture, SignalScheduleExpectation expected, ReplayBatchResult actual)
    {
        SignalScheduleComparison.Verify(fixture, expected, actual.Schedule);
        GridComparison.VerifyResult(expected.Replay.Series, actual.Replay, fixture.Replay.Instrument,
            fixture.Replay.Options, withSignalActions: true);
    }

    private static void VerifyTrace(ReplayDataset dataset, SignalScheduleFixture fixture,
        SignalScheduleExpectation expected, ScheduledReplaySignals schedule)
    {
        var trace = new List<GridEvent>();
        var traced = ReplayEngine.RunSeries(schedule.PrepareReplay(dataset), trace.Add);
        GridComparison.Verify(expected.Replay, traced, trace, fixture.Replay.Instrument, fixture.Replay.Options, withSignalActions: true);
    }

    internal static void AssertHistory(LoadedReplayHistory expected, LoadedReplayHistory actual)
    {
        Assert.Equal(expected.Window.Trade, actual.Window.Trade);
        Assert.Equal(expected.Window.Mark, actual.Window.Mark);
        Assert.Equal(expected.Window.ExecutionTrade, actual.Window.ExecutionTrade);
        Assert.Equal(expected.Window.ExecutionMark, actual.Window.ExecutionMark);
        Assert.Equal(expected.Window.Coverage, actual.Window.Coverage);
        Assert.Equal(expected.Data.Instrument, actual.Data.Instrument);
        Assert.Equal(expected.Data.Funding, actual.Data.Funding);
        Assert.Equal(expected.Data.Warm.Keys, actual.Data.Warm.Keys);
        foreach (var (interval, bars) in expected.Data.Warm)
        {
            Assert.Equal(bars, actual.Data.Warm[interval]);
        }
    }
}
