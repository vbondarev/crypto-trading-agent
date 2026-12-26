using System.Text.Json;
using Simulator.Application.Studies;
using Simulator.WebApi.Integrations;
using Xunit;
using Simulator.Application.Storage.CandleHistory;
using Simulator.Application.Storage.News;
using Simulator.Application.Storage.Repositories;

namespace Simulator.Postgres.Tests;

public sealed class NewsPhaseTests : TestDatabase
{
    [Theory]
    [InlineData("2024-06-01")]
    [InlineData("2024-06-01T00:00:00")]
    [InlineData("Sat, 1 Jun 2024 00:00:00")]
    public void NeverAssumeMidnightOrLocalZone(string date)
    {
        var item = Assert.Single(NewsSource.Parse("example", "https://example.org/feed",
            $"<rss><channel><item><title>Policy</title><link>https://example.org/post</link><pubDate>{date}</pubDate></item></channel></rss>"));
        Assert.Null(item.Published);
        Assert.Equal(date, item.Record!.PublishedAs);
        Assert.Equal("Нет точного времени", item.Phase);
    }

    private const long Hour = MarketInput.Hour;
    private const long Week = 168 * Hour;
    private static readonly long Start = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();

    private static Publication Exchange(string title, string slug, long at)
    {
        var record = new { title, url = "https://announcements.bybit.com/" + slug, publishTime = at };
        var body = JsonSerializer.Serialize(new { retCode = 0, result = new { list = new[] { record } } });
        return Assert.Single(NewsSource.Parse("Bybit", NewsFixture.Address("Bybit"), body));
    }

    [Fact]
    public void EditorialOnThePublishersSiteCannotProveARelease()
    {
        var source = NewsFixture.Exchange("Bybit") with
        {
            Id = "local", Publisher = "issuer", Category = "macro", Format = "rss",
            Url = "https://example.org/feed", Competence = "release:/press/",
        };
        var item = new Publication("local", "https://example.org/press/1", "Release", "message", "issuer", 1);
        var phase = new NewsAnalysis.PhaseWindow("Сообщение", 2, null, null);
        string? Check(Publication candidate) => NewsProof.Check(new("test", 2, [new("id", candidate, 2, 2, "test")]),
            phase, [source], [new("a", "id", "issuer", candidate.Title, "exchange", phase.Phase, 1, 2, null, false)],
            "ETHUSDT", 3).Evidence;
        Assert.Equal("id", Check(item));
        Assert.Null(Check(item with { Url = "https://example.org/opinion/1" }));
        Assert.Null(Check(item with { Title = "Op-ed on policy" }));
        Assert.Null(Check(item with { Title = "Weekly review" }));
        Assert.Null(Check(item with { Url = "https://other.org/press/1" }));
    }

    [Fact]
    public void ConfirmationIsSpecificToPhaseMarketIssuerAndHistoricalCutoff()
    {
        var planned = PublicationPhases.ClassifyPublic(Exchange(
            "Bybit will list BTCUSDT Perpetual Contract at 2026-12-01 04:00 UTC", "plan", Start));
        var done = PublicationPhases.ClassifyPublic(Exchange(
            "Bybit has listed BTCUSDT Perpetual Contract at 2026-12-01 04:00 UTC", "done", Start + 5 * Hour));
        var channel = NewsFixture.Exchange("Bybit") with { Competence = "venue:BYBIT:PERPETUAL CONTRACT" };
        var facts = new NewsAnalysis.Fact("plan", Start,
            [new("plan", planned, Start, Start, "archive"), new("done", done, Start + 5 * Hour, Start + 5 * Hour, "archive")]);
        var announcement = new NewsAnalysis.PhaseWindow("Анонс", Start, null, null);
        var execution = new NewsAnalysis.PhaseWindow("Факт", Start + 5 * Hour, null, null);
        var cutoff = Start + 6 * Hour;
        var claims = new List<NewsDay.Claim>
        {
            new("a", "plan", "Bybit", planned.Title, "exchange", "Анонс", Start, Start, null, false),
        };
        Assert.Equal("plan", NewsProof.Check(facts, announcement, [channel], claims, "BTCUSDT", cutoff).Evidence);
        Assert.Null(NewsProof.Check(facts, execution, [channel], claims, "BTCUSDT", cutoff).Evidence);
        claims.Add(new("b", "done", "Bybit", done.Title, "exchange", "Факт", execution.Time, execution.Time, null, false));
        Assert.Equal("done", NewsProof.Check(facts, execution, [channel], claims, "BTCUSDT", cutoff).Evidence);
        Assert.Null(NewsProof.Check(facts, execution, [channel], claims, "BTCUSDT", execution.Time).Evidence);
        var renamed = PublicationPhases.ClassifyPublic(Exchange(
            "Bybit has listed BTCUSDT Perpetual Contract at 2026-12-01 04:00 UTC", "done", execution.Time)
            with { Source = "another-channel" });
        Assert.Equal("Факт", renamed.Phase);
        Assert.Equal("done", NewsProof.Check(facts with { Versions = [facts.Versions[1] with { Item = renamed }] },
            execution, [channel with { Id = renamed.Source }], claims, "BTCUSDT", cutoff).Evidence);
        Assert.Null(NewsProof.Check(facts, execution, [channel], claims, "ETHUSDT", cutoff).Evidence);
        foreach (var wrong in new[]
        {
            channel with { Trial = true }, channel with { Purpose = "context" }, channel with { Purpose = "discovery" },
            channel with { Competence = "venue:BYBIT:SPOT" }, channel with { Publisher = "OKX" },
        })
        {
            Assert.Null(NewsProof.Check(facts, execution, [wrong], claims, "BTCUSDT", cutoff).Evidence);
        }
        claims.Add(claims[1] with { Id = "c", Supersedes = "b", Withdrawn = true });
        Assert.Null(NewsProof.Check(facts, execution, [channel], claims, "BTCUSDT", cutoff).Evidence);
    }

    [Fact]
    public void RetractionRequiresTheSameProject()
    {
        var item = PublicationPhases.ClassifyPublic(Exchange(
            "Bybit will list BTCUSDT Perpetual Contract at 2026-12-01 04:00 UTC", "scope", Start));
        var channel = NewsFixture.Exchange("Bybit") with { Competence = "venue:BYBIT:PERPETUAL CONTRACT", Asset = "coin:1" };
        var fact = new NewsAnalysis.Fact("plan", Start, [new("plan", item, Start, Start, "archive")]);
        var phase = new NewsAnalysis.PhaseWindow("Анонс", Start, null, null);
        var claims = new List<NewsDay.Claim>
        {
            new("a", "plan", "Bybit", item.Title, "coin:1", "Анонс", Start, Start, null, false),
        };
        Assert.Equal("plan", NewsProof.Check(fact, phase, [channel], claims, "BTCUSDT", Start + Hour).Evidence);
        claims.Add(claims[0] with { Id = "wrong", Scope = "coin:2", Available = Start + 1,
            Supersedes = NewsProof.DocumentId(channel, item.Url), Withdrawn = true });
        Assert.Equal("plan", NewsProof.Check(fact, phase, [channel], claims, "BTCUSDT", Start + Hour).Evidence);
        claims.Add(claims[^1] with { Id = "revoked", Scope = "coin:1" });
        Assert.Null(NewsProof.Check(fact, phase, [channel], claims, "BTCUSDT", Start + Hour).Evidence);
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
        var store = new TestStores(Connection);
        var token = TestContext.Current.CancellationToken;
        var control = Start + 3 * Hour;
        var at = control + Week;
        var cutoff = at + Hour;
        var background = Exchange("SOL update", "sol", Start);
        foreach (var i in new[] { -2, -1, 1, 2 })
        {
            var time = control + i * Hour;
            await store.Contexts.Archive([background], time, token);
            await store.Contexts.RecordCoverage("Bybit", time - 1, time, 1, 1, token);
        }
        await store.Contexts.Archive([Exchange("BTC announcement", "btc", at)], at, token);
        async Task<int> Controls()
        {
            var archive = await store.Contexts.Revisions(cutoff, token);
            var coverage = NewsAnalysis.Coverage(await store.Contexts.CoverageTimes(cutoff, "BTCUSDT", token), ["Bybit"], Start, cutoff);
            var facts = NewsAnalysis.Select(archive, ["Bybit"], "BTCUSDT", Start, cutoff);
            var report = NewsAnalysis.Calculate(facts, coverage, Bars(at), Start, cutoff, token);
            return Assert.Single(report.Events, e => e.Fact.Time == at).Reaction.Controls;
        }
        Assert.Equal(0, await Controls());
        await store.Contexts.Archive([background], control, token);
        Assert.Equal(0, await Controls());
        await store.Contexts.RecordCoverage("Bybit", control - 1, control, 1, 1, token);
        Assert.Equal(1, await Controls());
        await store.Contexts.Archive([Exchange("BTC second announcement", "btc2", control)], control, token);
        Assert.Equal(0, await Controls());
    }

    [Fact]
    public async Task AnnouncementAndConfirmedListingRetainSeparateWindows()
    {
        var store = new TestStores(Connection);
        var token = TestContext.Current.CancellationToken;
        var at = Start + Week;
        var plan = Exchange("Bybit will list BTCUSDT Spot at 2026-12-08 04:00 UTC", "plan", at);
        var actual = Exchange("Bybit has listed BTCUSDT Spot at 2026-12-08 04:00 UTC", "done", at + 5 * Hour);
        await store.Contexts.Archive([plan], at, token);
        await store.Contexts.Archive([actual], at + 5 * Hour, token);
        var end = at + 7 * Hour;
        var archive = await store.Contexts.Revisions(end, token);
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
    public async Task RevisionInsidePeriodUsesItsOwnPriorRegimeForControls()
    {
        var store = new TestStores(Connection);
        var token = TestContext.Current.CancellationToken;
        var control = Start + 3 * Hour;
        var at = control + Week;
        var first = Start - Hour;
        await store.Contexts.Archive([Exchange("BTC announcement", "btc", first)], first, token);
        await store.Contexts.Archive([Exchange("BTC update", "btc", first)], at, token);
        var end = at + 2 * Hour;
        var facts = NewsAnalysis.Select(await store.Contexts.Revisions(end, token), ["Bybit"], "BTCUSDT", Start, end);
        var fact = Assert.Single(facts);
        Assert.Equal(at, fact.Time);
        Assert.Equal(first, fact.Versions[0].Available);
        Assert.Equal("Новая редакция", Assert.Single(fact.Phases).Phase);
        var coverage = NewsAnalysis.Coverage(new() { ["Bybit"] = [control - 2 * Hour, control - Hour, control,
            control + Hour, control + 2 * Hour] }, ["Bybit"], Start, end);

        int Count(decimal close, decimal high, decimal outcome)
        {
            // На момент анонса BTC рос при диапазоне 50%, перед контрольной датой падал при 40%.
            var input = Bars(at)[0];
            var old = new Minute("BTCUSDT", first - 2 * Hour, first - Hour, first - Hour,
                100, 130, 80, 110, 100, MarketInput.HourSource);
            var hours = input.Hours.Select(b => b.Opened == at - 2 * Hour ? b with { Close = close, High = high }
                : b.Opened == at ? b with { Close = outcome } : b).Prepend(old).ToArray();
            var result = NewsAnalysis.Calculate(facts, coverage, [input with { Hours = hours }], Start, end, token);
            return Assert.Single(result.Events).Reaction.Controls;
        }

        Assert.Equal(1, Count(98, 120, 110));
        Assert.Equal(1, Count(98, 120, 90));
        Assert.Equal(0, Count(102, 120, 110));
        Assert.Equal(0, Count(98, 130, 110));
    }

    private static Publication ProjectCopy(string title, string original)
    {
        var source = new ProjectSource("BTCUSDT", "bitcoin", "https://example.org/feed", "example.org", "rss", "proof", "verified", null);
        var xml = $"<rss><channel><item><title>{title}</title><link>https://example.org/copy</link>" +
            $"<guid isPermaLink=\"true\">{original}</guid></item></channel></rss>";
        return Assert.Single(NewsSource.Parse("Project", source.Url, xml, source));
    }

    [Fact]
    public async Task ExplicitRescheduleJoinsReprintAndFactButNotOtherVenueOrIndependentDate()
    {
        var store = new TestStores(Connection);
        var token = TestContext.Current.CancellationToken;
        var at = Start + Week;
        var announcement = Exchange("Bybit will list BTCUSDT Spot at 2026-12-08 04:00 UTC", "plan", at);
        var copy = ProjectCopy(announcement.Title, announcement.Url);
        var move = Exchange("Bybit postpones BTCUSDT Spot listing from 2026-12-08 04:00 UTC to 2026-12-08 06:00 UTC", "delay", at + Hour);
        var actual = Exchange("Bybit has listed BTCUSDT Spot at 2026-12-08 06:00 UTC", "done", at + 7 * Hour);
        var independent = Exchange("Bybit will list BTCUSDT Spot at 2026-12-08 08:00 UTC", "separate", at);
        const string other = """{"code":"0","data":[{"details":[{"title":"OKX will list BTCUSDT Spot at 2026-12-08 04:00 UTC","url":"https://www.okx.com/own","pTime":"123"}]}]}""";
        var okx = Assert.Single(NewsSource.Parse("OKX", NewsFixture.Address("OKX"), other));
        await store.Contexts.Archive([announcement, independent, okx], at, token);
        await store.Contexts.Archive([copy], at + 1, token);
        await store.Contexts.Archive([move], at + Hour, token);
        await store.Contexts.Archive([actual], at + 7 * Hour, token);
        var end = at + 9 * Hour;
        var revisions = await store.Contexts.Revisions(end, token);
        var channels = new[] { "Bybit", "Project", "OKX" };
        var early = NewsAnalysis.Select(revisions, channels, "BTCUSDT", Start, at + Hour);
        Assert.Equal(2, Assert.Single(early, e => e.Versions[0].Item.Url == announcement.Url).Versions.Length);
        var events = NewsAnalysis.Select(revisions, channels, "BTCUSDT", Start, end);
        Assert.Equal(3, events.Length);
        var listing = Assert.Single(events, e => e.Versions.Length == 4);
        Assert.Equal(["Bybit", "Project", "Bybit", "Bybit"], listing.Versions.Select(x => x.Item.Source));
        Assert.Equal(["Анонс", "Перенос", "Реализация · ретроспективно", "Факт"], listing.Phases.Select(x => x.Phase));
        Assert.Equal(at + 6 * Hour, listing.Phases[2].Time);
        Assert.DoesNotContain(listing.Phases, x => x.Time == at + 4 * Hour);
    }

    [Fact]
    public void EachUndatedRevisionRetainsItsWindowAndOnlyProvenCopiesAreJoined()
    {
        var first = Exchange("BTC Update", "original", Start);
        var copy = ProjectCopy(first.Title, first.Url);
        var unrelated = Exchange("BTC Update", "other", Start);
        var second = Exchange("BTC Update v2", "original", Start);
        var third = Exchange("BTC Update v3", "original", Start);
        Publication.Revision[] archive =
        [
            new("1", first, Start, Start, "test"),
            new("2", copy, Start + 1, Start + 1, "test"),
            new("3", unrelated, Start, Start, "test"),
            new("4", second, Start + Hour, Start + Hour, "test"),
            new("5", third, Start + 2 * Hour, Start + 2 * Hour, "test"),
        ];
        var events = NewsAnalysis.Select(archive, ["Bybit", "Project"], "BTCUSDT", Start, Start + 3 * Hour);
        Assert.Equal(2, events.Length);
        var updated = Assert.Single(events, e => e.Versions.Length == 4);
        Assert.Equal([Start, Start + Hour, Start + 2 * Hour], updated.Phases.Select(p => p.Time));
        var withoutLink = archive.Select(v => v.Id == "2" ? v with { Item = ProjectCopy(first.Title, "https://example.org/unrelated") } : v).ToArray();
        Assert.Equal(3, NewsAnalysis.Select(withoutLink, ["Bybit", "Project"], "BTCUSDT", Start, Start + 3 * Hour).Length);
    }

    [Fact]
    public void StaticDocumentsAreNotEventsAndSameTitleAloneDoesNotJoinTwoVenues()
    {
        var source = new ProjectSource("BTCUSDT", "bitcoin", "https://example.org/", "example.org", "html", "proof", "verified", null);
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
