using Microsoft.Extensions.DependencyInjection;
using Simulator.WebApi.Integrations;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Simulator.Application.Studies;
using Simulator.Contracts.Studies;
using Xunit;
using Simulator.Application.Storage.CandleHistory;
using Simulator.Persistence.Database;
using Simulator.Application.Storage.Repositories;

namespace Simulator.Postgres.Tests;

using Research = Simulator.Contracts.Studies.Research;

public sealed class MarketTests : TestDatabase
{
    private const long Hour = MarketInput.Hour;

    [Fact]
    public async Task InputBoundariesAndImmutableRevisions()
    {
        var store = Stores();
        var history = Stores();
        var bar = new Minute("SOLUSDT", 0, Hour, Hour, 1, 2, 1, 1, 0, MarketInput.HourSource);
        Assert.Null(MarketInput.Check(bar, bar.Symbol, Hour, 60));
        Assert.NotNull(MarketInput.Check(bar, bar.Symbol, Hour - 1, 60));
        Assert.NotNull(MarketInput.Check(bar with { Volume = null }, bar.Symbol, Hour, 60));
        var inputId = (await store.Research.Create("input", JsonSerializer.SerializeToElement(1), Calculate(4).Conditions, _ => Task.FromResult("v"), token: TestContext.Current.CancellationToken)).Run!.Id;
        await store.Market.PinHours(inputId, bar.Symbol, 0, [bar], token: TestContext.Current.CancellationToken);
        await store.Market.PinHours(inputId, bar.Symbol, 0, [], token: TestContext.Current.CancellationToken);
        var restored = Stores();
        Assert.Equal(bar, Assert.Single((await restored.Market.Hours(inputId, bar.Symbol, 0, TestContext.Current.CancellationToken))!));
        Assert.Equal(bar, Assert.Single((await store.Market.Earlier(inputId, bar.Symbol, token: TestContext.Current.CancellationToken))));
        var rows = Enumerable.Range(60, 61).Select(i => bar with
        {
            Opened = i * 60000L, Closed = (i + 1) * 60000L, Available = 3 * Hour, Source = ResearchContract.Source,
        }).ToArray();
        await history.Importer.Import(rows.Select(x => JsonSerializer.Serialize(x)), token: TestContext.Current.CancellationToken);
        var conditions = new Conditions(bar.Symbol, "LONG", DateTimeOffset.UnixEpoch.AddHours(1),
            DateTimeOffset.UnixEpoch.AddHours(2), 50, 500, 5, 50, 10, 10, 20);
        var run = new Research("test", conditions, "v", 1) { DataVersion = (await history.Reader.Revision(token: TestContext.Current.CancellationToken)) + "-pin" };
        await history.Importer.Import([JsonSerializer.Serialize(rows[0] with { Close = 2 })], token: TestContext.Current.CancellationToken);
        var input = await MarketInput.Read(history.Reader, run, bar.Symbol, [bar], false, TestContext.Current.CancellationToken);
        Assert.Equal(2, input.Hours.Length);
        Assert.Equal(2 * Hour, input.Graph.Last().Closed);
        Assert.Equal(1m, input.Graph.First().Close);
    }

    [Fact]
    public async Task SnapshotIsBoundToOwnerGenerationAndAcceptedVersion()
    {
        var store = Stores();
        var token = TestContext.Current.CancellationToken;
        await using var db = new ResearchDb(OwnerConnection);
        var report = Calculate(4);
        var run = (await store.Research.Create("key", JsonSerializer.SerializeToElement(new { }), report.Conditions,
            _ => Task.FromResult("v"), owner: "owner", profile: Guid.NewGuid(), token: TestContext.Current.CancellationToken)).Run!;
        run = (await store.Research.Change(run, run with { DataVersion = "1", Sequence = 1, ContextRead = true, Session = "session" }, token: TestContext.Current.CancellationToken))!;
        var hour = new Minute("SOLUSDT", 0, Hour, Hour, 1, 2, 1, 1, 0, MarketInput.HourSource);
        await store.Market.PinHours(run.Id, hour.Symbol, 0, [hour], token);
        report = report with { Run = run.Id };
        var json = JsonSerializer.Serialize(report, ResearchProtocol.Json);
        Assert.Equal(json, await store.Research.SaveCalculationAsync(run, json, token));
        var digest = ResearchProtocol.Hash(json);
        Assert.False((await store.Research.AcceptMarket(run, "wrong", report, token: TestContext.Current.CancellationToken)));
        Assert.False((await store.Research.AcceptMarket(run with { Generation = 2 }, digest, report, token: TestContext.Current.CancellationToken)));
        Assert.False((await store.Research.AcceptMarket(run, digest, report with { Version = "2" }, token: TestContext.Current.CancellationToken)));
        Assert.True((await store.Research.AcceptMarket(run, digest, report, token: TestContext.Current.CancellationToken)));
        Assert.False((await store.Research.AcceptMarket(run, digest, report, token: TestContext.Current.CancellationToken)));
        Assert.Null((await store.Research.Snapshot(run.Id, "owner", token: TestContext.Current.CancellationToken)));
        var accepted = (await store.Research.Read(run.Id, token: TestContext.Current.CancellationToken))!;
        await store.Research.Change(accepted, (accepted with { Probe = false }).Finish(ResearchStatus.MarketReady), token: TestContext.Current.CancellationToken);
        await DatabaseAccess.MigrateAsync(OwnerConnection, token);
        var restarted = Stores();
        Assert.Equal(hour, Assert.Single((await restarted.Market.Hours(run.Id, hour.Symbol, 0, token))!));
        Assert.Null((await restarted.Research.Snapshot(run.Id, "other", token: TestContext.Current.CancellationToken)));
        Assert.Empty((await restarted.Research.Archive("other", token: TestContext.Current.CancellationToken)));
        Assert.Equal(run.Id, Assert.Single((await restarted.Research.Archive("owner", token: TestContext.Current.CancellationToken))).Id);
        Assert.Null(await restarted.Research.SaveCalculationAsync(run, "{}", token));
        Assert.Equal(json, (await restarted.Research.Snapshot(run.Id, "owner", token: TestContext.Current.CancellationToken)));
    }

    [Fact]
    public async Task CalculationRejectsStaleSessionAndDataVersion()
    {
        var store = Stores();
        var token = TestContext.Current.CancellationToken;
        var run = await StartCalculationAsync(store, token);
        var next = (await store.Research.Change(run, run with { Generation = run.Generation + 1, Session = "next" }, token))!;
        var current = (await store.Research.Change(next, next with { DataVersion = "2" }, token))!;

        Assert.Null(await store.Research.SaveCalculationAsync(run with { DataVersion = current.DataVersion }, "{}", token));
        Assert.Null(await store.Research.SaveCalculationAsync(next, "{}", token));
        Assert.Null(await store.Research.Calculation(current.Id, token));
        Assert.Equal("{}", await store.Research.SaveCalculationAsync(current, "{}", token));
    }

    [Fact]
    public async Task ParallelCalculationsReturnTheSamePersistedResult()
    {
        var store = Stores();
        var token = TestContext.Current.CancellationToken;
        var run = await StartCalculationAsync(store, token);
        const string first = """{"market":"first"}""";
        const string second = """{"market":"second"}""";

        var results = await Task.WhenAll(store.Research.SaveCalculationAsync(run, first, token), store.Research.SaveCalculationAsync(run, second, token));
        var saved = await store.Research.Calculation(run.Id, token);

        Assert.True(saved is first or second);
        Assert.All(results, result => Assert.Equal(saved, result));
    }

    [Fact]
    public async Task FailedJournalCommitRollsBackMarketAcceptance()
    {
        var token = TestContext.Current.CancellationToken;
        var store = Stores();
        var run = await StartCalculationAsync(store, token);
        var report = Calculate(4) with { Run = run.Id };
        var json = JsonSerializer.Serialize(report, ResearchProtocol.Json);
        var digest = ResearchProtocol.Hash(json);
        await using var scope = store.CreateScope();
        var reports = scope.ServiceProvider.GetRequiredService<IResearchReports>();
        Assert.Equal(json, await reports.SaveCalculationAsync(run, json, token));
        await using var db = new ResearchDb(OwnerConnection);
        await FailWritesAsync(db, token);

        var error = await Assert.ThrowsAsync<PostgresException>(() => reports.AcceptMarket(run, digest, report, token));
        Assert.Equal(PostgresErrorCodes.DiskFull, error.SqlState);
        var result = await db.MarketResults.AsNoTracking().SingleAsync(token);
        Assert.Null(result.Snapshot);
        Assert.Null(result.AcceptedAt);
        Assert.Equal(run.Version, await store.Research.LatestVersion(token));
        Assert.Equal(1, (await reports.Read(run.Id, token))!.Sequence);

        await db.Database.ExecuteSqlRawAsync("DROP FUNCTION fail_write() CASCADE", token);
        Assert.True(await reports.AcceptMarket(run, digest, report, token));
        Assert.Equal(2, (await reports.Read(run.Id, token))!.Sequence);
    }

    [Fact]
    public async Task AcceptanceRechecksTrackedSessionUnderLock()
    {
        var token = TestContext.Current.CancellationToken;
        var store = Stores();
        var run = await StartCalculationAsync(store, token);
        var report = Calculate(4) with { Run = run.Id };
        var json = JsonSerializer.Serialize(report, ResearchProtocol.Json);
        await using var scope = store.CreateScope();
        var reports = scope.ServiceProvider.GetRequiredService<IResearchReports>();
        Assert.Equal(json, await reports.SaveCalculationAsync(run, json, token));
        var db = scope.ServiceProvider.GetRequiredService<ResearchDb>();
        await db.ResearchRuns.SingleAsync(token);
        var next = (await store.Research.Change(run, run with { Generation = run.Generation + 1, Session = "next" }, token))!;
        Assert.False(await reports.AcceptMarket(run, ResearchProtocol.Hash(json), report, token));
        Assert.Equal(next.Version, (await reports.Read(run.Id, token))!.Version);
    }

    private static async Task<Research> StartCalculationAsync(TestStores store, CancellationToken token)
    {
        var run = (await store.Research.Create("calculation", JsonSerializer.SerializeToElement(1), Calculate(4).Conditions,
            _ => Task.FromResult("v"), token: token)).Run!;
        return (await store.Research.Change(run, run with { DataVersion = "1", Sequence = 1, ContextRead = true, Session = "session" }, token))!;
    }

    [Theory]
    [InlineData(1)]
    [InlineData(15)]
    [InlineData(17)]
    [InlineData(30)]
    [InlineData(59)]
    public async Task MinuteEdgesPreserveWarmupAndExactContext(int offset)
    {
        var token = TestContext.Current.CancellationToken;
        var start = new DateTimeOffset(2024, 3, 31, 10, offset, 0, TimeSpan.FromHours(3));
        var t = start.ToUnixTimeMilliseconds();
        var floor = t - offset * 60000L;
        var conditions = new Conditions("SOLUSDT", "LONG", start, start.AddHours(48), 50, 500, 5, 50, 10, 10, 20);
        var store = Stores();
        var history = Stores();
        var run = (await store.Research.Create("edges", JsonSerializer.SerializeToElement(1), conditions, _ => Task.FromResult("v"), token: TestContext.Current.CancellationToken)).Run!;
        var edges = MarketInput.Edges(start);
        Assert.Empty(MarketInput.Edges(start.AddMinutes(-offset)));
        Assert.Equal((floor, t), edges[0]);
        Assert.Equal(start.AddDays(-7).ToUnixTimeMilliseconds() - 60000, edges[1].From);
        Assert.Equal(start.AddMonths(-1).ToUnixTimeMilliseconds() - 60000, edges[2].From);
        foreach (var symbol in run.Instruments())
        {
            Minute M(long time, decimal price) => new(symbol, time, time + 60000, time + 60000,
                price, price, price, price, 1, ResearchContract.Source);
            await history.Importer.Import(Enumerable.Range(0, 2881).Select(i => JsonSerializer.Serialize(M(t + i * 60000L, 200 + i))), token: TestContext.Current.CancellationToken);
            await store.Market.PinHours(run.Id, symbol, floor - 800 * Hour, Enumerable.Range(0, 800).Select(i =>
            {
                var open = floor - (800 - i) * Hour;
                return new Minute(symbol, open, open + Hour, open + Hour, 100, 100, 100, 100, 60, MarketInput.HourSource);
            }).ToArray(), token: TestContext.Current.CancellationToken);
            for (var i = 0; i < edges.Length; i++)
            {
                var (a, b) = edges[i];
                await store.Market.PinHours(run.Id, symbol, -1L - i, Enumerable.Range(0, (int)((b - a) / 60000))
                    .Select(j => M(a + j * 60000L, i == 0 ? 120 : i == 1 ? 100 : 80)).ToArray(), token: TestContext.Current.CancellationToken);
            }
        }
        run = run with { DataVersion = (await history.Reader.Revision(token: TestContext.Current.CancellationToken)) + "-pin" };
        async Task<MarketInput> Read(string symbol, Research study, long? missing) =>
            await MarketInput.Read(history.Reader, study, symbol, (await store.Market.Earlier(run.Id, symbol, token: TestContext.Current.CancellationToken))
                .Where(b => b.Source == MarketInput.HourSource || b.Opened != missing).ToList(),
                missing.HasValue, token);
        async Task<MarketAnalysis.Report> Report(long? gap) =>
            MarketAnalysis.Calculate(run, await Task.WhenAll(run.Instruments().Select(s => Read(s, run, gap))), token);
        var full = await Report(null);
        Assert.Equal(new[] { 47, 44, 24 }, full.Horizons.Select(h => h.Observations));
        Assert.All(full.Chart, s =>
        {
            Assert.Equal(20m, s.Week);
            Assert.Equal(50m, s.Month);
            Assert.Equal(t + 60000, s.Points[0].Time);
            Assert.Equal(0m, s.Points[0].Percent);
            Assert.Equal(t + 48 * Hour, s.Points[^1].Time);
        });
        var boundary = (await Read(conditions.Symbol, run, null)).Hours[800];
        Assert.Equal(60m, boundary.Volume);
        Assert.Equal(120m, boundary.Open);
        Assert.Equal(259m - offset, boundary.Close);
        Assert.Equal(floor + Hour, boundary.Available);
        var exchange = new SimulatedMinutes();
        var source = new MarketSource(exchange, store.Market, history.Reader, history.Loader(exchange, null));
        var options = new StructureOptions
        {
            Scales = ["H1", "H4", "D1", "M15"], Window = 3, Period = 14, Multiplier = 1,
            Depths = [0.5m, 1, 2, 3, 5], Horizons = [4, 12, 24], BounceDistances = [0.5m, 1],
            Continuations = [0.5m, 1], Costs = [new(1, 1), new(2, 1), new(1, 2)], Reversals = [1], PercentZones = [1], AtrZones = [0.5m],
        };
        var structure = await source.Structure(run, options, _ => Task.CompletedTask, token);
        var budget = new CandleBudget();
        budget.Update(64000000, 100);
        using var cache = new CandleCache(budget, token);
        var cached = Stores(cache: cache);
        var replay = new MarketSource(exchange, cached.Market, cached.Reader, cached.Loader(exchange, null));
        var repeated = await replay.Structure(run, options, _ => Task.CompletedTask, token);
        Assert.Equal(JsonSerializer.Serialize(structure), JsonSerializer.Serialize(repeated));
        foreach (var scale in structure.Scales)
        {
            var bar = scale.Samples[0].Bar;
            if (scale.Name == "M15")
            {
                Assert.Equal(floor + (offset + 14) / 15 * 900000L, bar.Time);
                Assert.True(bar.Time >= t);
                continue;
            }
            Assert.Equal(floor - floor % scale.Interval, bar.Time);
            Assert.NotNull(bar.Atr);
            if (scale.Name == "H1")
            {
                Assert.Equal(120m, bar.Open);
                Assert.Equal(259m - offset, bar.Close);
                Assert.Equal(floor + Hour, bar.Known);
            }
        }
        Assert.All((await Report(floor)).Horizons, h => Assert.Equal(0, h.Observations));
        var weekGap = (await Report(edges[1].From)).Chart[0];
        Assert.Null(weekGap.Week);
        Assert.Equal(50m, weekGap.Month);
        var monthGap = (await Report(edges[2].From)).Chart[0];
        Assert.Equal(20m, monthGap.Week);
        Assert.Null(monthGap.Month);
        var shortRun = run with { Conditions = conditions with { End = start.AddMinutes(1) } };
        var single = await Read(conditions.Symbol, shortRun, null);
        Assert.Single(single.Graph);
        Assert.True(single.Hours[^1].Closed <= t + 60000);
    }

    [Fact]
    public async Task ArchivedTechnicalReportsAreScopedImmutableAndReadableWithFreshGrants()
    {
        var token = TestContext.Current.CancellationToken;
        var store = Stores().Research;
        var reports = new Dictionary<string, string>();
        foreach (var version in new[] { "1", "2" })
        {
            var market = Calculate(4) with { Version = version };
            var run = (await store.Create("key" + version, JsonSerializer.SerializeToElement(new { }), market.Conditions,
                _ => Task.FromResult("v"), owner: "owner", profile: Guid.NewGuid(), token: token)).Run!;
            run = (await store.Change(run, run with { DataVersion = version, Sequence = 1, ContextRead = true, Session = "session" }, token))!;
            market = market with { Run = run.Id };
            var calculation = JsonSerializer.Serialize(market, ResearchProtocol.Json);
            await store.SaveCalculationAsync(run, calculation, token);
            Assert.True(await store.AcceptMarket(run, ResearchProtocol.Hash(calculation), market, token));
            run = (await store.Read(run.Id, token))!;
            Assert.False(await store.AcceptTechnical(run, "{}", token));
            run = (await store.Change(run, run with { NewsDigest = "events", NewsConclusion = "coverage" }, token))!;
            var report = new TechnicalReport(new(run.Id, market.Conditions.Symbol, version, "source",
                ResearchProtocol.Hash(version), 0, Hour, [], new() { [1] = 2 }), true, "summary");
            var body = JsonSerializer.Serialize(report, ResearchProtocol.Json);
            Assert.False(await store.AcceptTechnical(run with { Generation = 99 }, body, token));
            Assert.False(await store.AcceptTechnical(run with { Session = "stale" }, body, token));
            Assert.True(await store.AcceptTechnical(run, body, token));
            Assert.False(await store.AcceptTechnical(run, "{}", token));
            run = (await store.Read(run.Id, token))!;
            Assert.Null(await TechnicalArchive.Ready(run.Id, "owner", store, token));
            var early = ResearchTransitions.Transition(run with { Conclusion = report.Conclusion }, new(CoordinatorStatus.Done));
            Assert.Equal(ResearchStatus.Error, early.State);
            var prior = run with { Conclusion = report.Conclusion, ApiVersion = version == "1" ? "v6-outcomes" : "v7-comparisons" };
            var final = prior.Finish(ResearchStatus.MarketReady);
            Assert.Equal(ResearchStatus.MarketReady, final.State);
            await store.Change(run, final, token);
            reports.Add(run.Id, body);
        }
        var fresh = Stores().Research;
        using var archive = new TechnicalArchive();
        foreach (var (id, body) in reports)
        {
            Assert.Null(await TechnicalArchive.Ready(id, "other", fresh, token));
            var digest = await TechnicalArchive.Ready(id, "owner", fresh, token);
            Assert.Equal(ResearchProtocol.Hash(body), digest);
            Assert.Equal(body, await fresh.Technical(id, digest!, token));
            var grant = new TechnicalArchive.Grant(archive.Issue("owner", id, digest!));
            var other = reports.Keys.Single(x => x != id);
            Assert.IsAssignableFrom<Microsoft.AspNetCore.Http.HttpResults.NotFound>(await TechnicalArchive.Read(other, grant, archive, fresh, token));
            var reply = await TechnicalArchive.Read(id, grant, archive, fresh, token);
            Assert.Equal(body, Assert.IsType<Microsoft.AspNetCore.Http.HttpResults.ContentHttpResult>(reply).ResponseContent);
            Assert.IsAssignableFrom<Microsoft.AspNetCore.Http.HttpResults.NotFound>(await TechnicalArchive.Read(id, grant, archive, fresh, token));
        }
    }

    private static MarketAnalysis.Report Calculate(int positive, bool late = false, string symbol = "SOLUSDT")
    {
        var start = DateTimeOffset.UnixEpoch.AddHours(1679);
        var run = new Research("test", new(symbol, "LONG", start, start.AddHours(48), 50, 500, 5, 50, 10, 10, 20),
            "v", 1) { DataVersion = "1" };
        MarketInput Series(string name)
        {
            var bars = Enumerable.Range(1, 1727).Select(i =>
            {
                var price = i % 240 == 0 ? 110 : i > 1 && i % 240 == 1 && (i / 240 <= positive || i == 1681) ? 111 : 100;
                return new Minute(name, (i - 1) * Hour, i * Hour, (late ? 1800 : i) * Hour,
                    100, price, 100, price, 1, MarketInput.HourSource);
            }).ToArray();
            return new(name, bars, [bars[1678], bars[1679], bars[^1]], "h", false);
        }
        return MarketAnalysis.Calculate(run, run.Instruments().Select(Series).ToArray(), TestContext.Current.CancellationToken);
    }
}
