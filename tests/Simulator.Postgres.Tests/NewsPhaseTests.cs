using System.Text.Json;
using Simulator.Application.Storage;
using Simulator.Application.Studies;
using Simulator.WebApi.Integrations;
using Xunit;

namespace Simulator.Postgres.Tests;

public sealed class NewsPhaseTests : TestDatabase
{
    private const long Hour = MarketInput.Hour;
    private const long Week = 168 * Hour;
    private static readonly long Start = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();

    private static Publication Exchange(string title, string slug, long at)
    {
        var record = new { title, url = "https://announcements.bybit.com/" + slug, publishTime = at };
        var body = JsonSerializer.Serialize(new { retCode = 0, result = new { list = new[] { record } } });
        return Assert.Single(NewsSource.Parse("Bybit", NewsSource.Address("Bybit"), body));
    }

    private static MarketInput[] Bars(long at)
    {
        var bars = new List<Minute>();
        foreach (var edge in new[] { at - Week, at })
        {
            for (var i = -2; i <= 7; i++)
            {
                var t = edge + i * Hour;
                bars.Add(new("BTCUSDT", t, t + Hour, t + Hour, 100, 120, 80, 100 + i, 100, MarketInput.HourSource));
            }
        }
        return [new("BTCUSDT", bars.ToArray(), [], "", false)];
    }

    [Fact]
    public async Task ControlsRequireHourlyObservationsAcrossTheEntireControlWindow()
    {
        var store = new ResearchStore(Connection);
        var token = TestContext.Current.CancellationToken;
        var control = Start + 3 * Hour;
        var at = control + Week;
        var cutoff = at + Hour;
        var background = Exchange("SOL update", "sol", Start);
        foreach (var i in new[] { -2, -1, 1, 2 })
        {
            await store.Archive([background], control + i * Hour, token);
        }
        await store.Archive([Exchange("BTC announcement", "btc", at)], at, token);
        async Task<int> Controls()
        {
            var archive = await store.Revisions(cutoff, token);
            var coverage = NewsAnalysis.Coverage(archive, ["Bybit"], Start, cutoff, await store.ObservationTimes(cutoff, token));
            var facts = NewsAnalysis.Select(archive, ["Bybit"], "BTCUSDT", Start, cutoff);
            var report = NewsAnalysis.Calculate(facts, coverage, Bars(at), Start, cutoff, token);
            return Assert.Single(report.Events, e => e.Fact.Time == at).Reaction.Controls;
        }
        Assert.Equal(0, await Controls());
        await store.Archive([background], control, token);
        Assert.Equal(1, await Controls());
        await store.Archive([Exchange("BTC second announcement", "btc2", control)], control, token);
        Assert.Equal(0, await Controls());
    }

    [Fact]
    public async Task AnnouncementAndConfirmedListingRetainSeparateWindows()
    {
        var store = new ResearchStore(Connection);
        var token = TestContext.Current.CancellationToken;
        var at = Start + Week;
        var plan = Exchange("Bybit will list BTCUSDT Spot at 2026-12-08 04:00 UTC", "plan", at);
        var actual = Exchange("Bybit has listed BTCUSDT Spot at 2026-12-08 04:00 UTC", "done", at + 5 * Hour);
        await store.Archive([plan], at, token);
        await store.Archive([actual], at + 5 * Hour, token);
        var end = at + 7 * Hour;
        var archive = await store.Revisions(end, token);
        var early = Assert.Single(NewsAnalysis.Select(archive, ["Bybit"], "BTCUSDT", Start, at + 5 * Hour));
        Assert.Equal("Анонс", Assert.Single(early.Phases).Phase);
        var facts = NewsAnalysis.Select(archive, ["Bybit"], "BTCUSDT", Start, end);
        var report = NewsAnalysis.Calculate(facts, [], Bars(at), Start, end, token);
        var entry = Assert.Single(report.Events);
        Assert.Equal(2, entry.Fact.Versions.Length);
        var execution = Assert.Single(entry.Fact.Phases, p => p.Time == at + 4 * Hour);
        Assert.Equal(3m, execution.Before!.Price);
        Assert.Equal(4m, execution.After!.Price);
        Assert.Equal(0m, entry.Reaction.After!.Price);
        var late = Assert.Single(NewsAnalysis.Select(archive, ["Bybit"], "BTCUSDT", at + Hour, end));
        Assert.Equal(at + 5 * Hour, late.Time);
        Assert.Equal("Факт", late.Versions.Last().Item.Phase);
    }

    [Fact]
    public void StaticDocumentsAreNotEventsAndSameTitleAloneDoesNotJoinTwoVenues()
    {
        var source = new ProjectSourceRow("BTCUSDT", "bitcoin", "https://example.org/", "example.org", "html", "proof", "verified", null);
        var doc = Assert.Single(NewsSource.Parse("Project", source.Url, "<title>BTC docs</title>", source));
        var first = Exchange("BTC Update", "a", Start);
        var second = first with { Source = "OKX", Url = "https://www.okx.com/b" };
        Publication.Revision[] archive =
        [
            new("1", doc, Start, Start, "test"),
            new("2", first, Start, Start, "test"),
            new("3", second, Start, Start, "test"),
        ];
        var facts = NewsAnalysis.Select(archive, ["Bybit", "OKX", "Project"], "BTCUSDT", Start, Start + Hour);
        Assert.Equal(2, facts.Length);
        Assert.All(facts, f => Assert.NotEqual("Project", Assert.Single(f.Versions).Item.Source));
    }
}
