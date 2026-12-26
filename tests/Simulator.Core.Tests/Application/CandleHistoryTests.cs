using System.Text.Json;
using Simulator.Application.Storage.CandleHistory;
using Simulator.Contracts.Studies;
using Xunit;

namespace Simulator.Core.Tests.Application;

public sealed class CandleHistoryTests
{
    private static readonly Minute First = new("BTCUSDT", 0, 60000, 61000, 1, 2, 1, 2, 1, "Bybit linear 1m");

    [Fact]
    public async Task AggregationUsesLastAvailabilityAndExcludesTheDecisionBoundary()
    {
        var token = TestContext.Current.CancellationToken;
        Minute[] rows =
        [
            First with { Available = 140000 },
            new("BTCUSDT", 60000, 120000, 121000, 2, 5, 0.5m, 4, 7, "Bybit linear 1m"),
            First with { Opened = 120000, Closed = 180000, Available = 181000 },
        ];
        var expected = new Minute("BTCUSDT", 0, 120000, 140000, 1, 5, 0.5m, 4, 8, "Bybit linear 1m");
        Assert.Equal(expected, Assert.Single(CandleAggregator.Aggregate(rows, 120000, 140001)));
        Assert.Equal(expected, await CandleAggregator.Aggregate(rows.ToAsyncEnumerable(), 120000, 140001, token).SingleAsync(token));
        Assert.Empty(CandleAggregator.Aggregate(rows, 120000, 140000));
        Assert.Empty(await CandleAggregator.Aggregate(rows.ToAsyncEnumerable(), 120000, 140000, token).ToArrayAsync(token));
    }

    [Fact]
    public async Task CoverageIncludesBothEdgesAndTheInteriorGap()
    {
        var token = TestContext.Current.CancellationToken;
        Minute[] rows = [First, First with { Opened = 180000, Closed = 240000 }];
        (long, long)[] gaps = [(-60000, 0), (60000, 180000), (240000, 300000)];
        Assert.Equal(gaps, CandleCoverage.Gaps(rows, -60000, 300000));
        Assert.Equal(gaps, await CandleCoverage.Gaps(rows.ToAsyncEnumerable(), -60000, 300000, token).ToArrayAsync(token));
        Assert.False(CandleCoverage.Complete(59, 0, 3600000, 1));
        Assert.True(CandleCoverage.Complete(1, 0, 3600000, 60));
    }

    [Fact]
    public async Task CancellationReachesBothAsyncInputStreams()
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var disposed = 0;
        async IAsyncEnumerable<Minute> Input([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token = default)
        {
            try
            {
                await Task.Yield();
                token.ThrowIfCancellationRequested();
                yield return First;
            }
            finally
            {
                disposed++;
            }
        }

        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await CandleAggregator.Aggregate(Input(CancellationToken.None), 60000, null, cancel.Token)
                .ToArrayAsync(TestContext.Current.CancellationToken));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await CandleCoverage.Gaps(Input(CancellationToken.None), 0, 60000, cancel.Token)
                .ToArrayAsync(TestContext.Current.CancellationToken));
        Assert.Equal(2, disposed);
    }

    [Fact]
    public async Task PreparationHashesEveryRevisionButChecksOnlyTheLatest()
    {
        var token = TestContext.Current.CancellationToken;
        var start = DateTimeOffset.UnixEpoch;
        var run = new Research("run", new Conditions("BTCUSDT", "LONG", start, start.AddMinutes(1),
            50, 500, 5, 50, 10, 10, 20), "v", 0);
        var source = new Versions([First, First with { Volume = 3 }, First with { Symbol = "ETHUSDT", Volume = 2 }]);
        var ready = await new HistoryPreparation(source).Prepare(run, token);
        Assert.Equal(ResearchStatus.Starting, ready.State);
        // Независимый SHA-256 трёх строк компактного JSON с LF после каждой строки.
        Assert.Equal("42-A1AD4954F3DC51ABB82992F8AA18D46C694C337AC861ACBFE3CEE664F037088F", ready.DataVersion);
        Assert.Equal("Ограничена ранняя история: BTCUSDT, ETHUSDT", ready.Warning);
        var invalid = new Versions([First, First with { Volume = null }]);
        var failed = await new HistoryPreparation(invalid).Prepare(run, token);
        Assert.Equal(ResearchStatus.MissingData, failed.State);
        Assert.Contains("нет корректного объёма", failed.Reason);
        Assert.Null(failed.DataVersion);
    }

    [Fact]
    public async Task ReaderUsesOnlyPublishedCorrections()
    {
        var token = TestContext.Current.CancellationToken;
        var corrected = First with { Available = 62000, Volume = 3 };
        var reader = new CandleReader(new Versions([First, corrected]), new CandleMetrics());
        Assert.Equal(First, await reader.Read("BTCUSDT", 0, 60000, 42, token, 70000, 62000).SingleAsync(token));
        Assert.Equal(corrected, await reader.Read("BTCUSDT", 0, 60000, 42, token, 70000, 62001).SingleAsync(token));
    }

    [Fact]
    public async Task ImportCommitsWholeBatchesAndDropsMalformedRemainder()
    {
        var token = TestContext.Current.CancellationToken;
        var batches = new List<Minute[]>();
        var importer = new HistoryImporter((bars, cancellation) =>
        {
            Assert.Equal(token, cancellation);
            batches.Add(bars);
            return Task.CompletedTask;
        });
        const string line = """{"symbol":"BTCUSDT","opened":0,"closed":60000,"available":61000,"open":1,"high":2,"low":1,"close":2,"volume":1,"source":"Bybit linear 1m"}""";
        using var input = new StringReader(string.Join('\n', Enumerable.Repeat(line, 251)));
        await importer.ImportAsync(input, token);
        Assert.Equal([250, 1], batches.Select(x => x.Length));
        Assert.All(batches.SelectMany(x => x), item => Assert.Equal(First, item));
        batches.Clear();
        await Assert.ThrowsAsync<JsonException>(() => importer.Import(Enumerable.Repeat(line, 251).Append("{"), token));
        Assert.Equal(250, Assert.Single(batches).Length);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => importer.ImportAsync([line], new CancellationToken(true)));
        Assert.Single(batches);
    }

    private sealed class Versions(Minute[] rows) : IHistoryReader
    {
        public Task<long> Revision(CancellationToken token = default) => Task.FromResult(42L);

        public IAsyncEnumerable<Minute> Stream(string symbol, int minutes, long from, long to, long revision, CancellationToken token)
        {
            Assert.Equal(42, revision);
            Assert.Equal(1, minutes);
            Assert.Equal(60000, to);
            return rows.Where(x => x.Symbol == symbol && x.Opened >= from && x.Opened < to).ToAsyncEnumerable();
        }
    }
}
