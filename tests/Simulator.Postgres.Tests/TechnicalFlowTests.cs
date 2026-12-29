using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Simulator.Persistence.Database;
using Microsoft.AspNetCore.Http;
using Serilog;
using Simulator.Application.Storage.CandleHistory;
using Simulator.Application.Studies;
using Simulator.Contracts.Diagnostics;
using Simulator.Contracts.Studies;
using Simulator.WebApi.Integrations;
using Xunit;

namespace Simulator.Postgres.Tests;

public sealed partial class TechnicalFlowTests : TestDatabase
{
    [Fact]
    public async Task SingleStudyRequiresAcceptedEventsStructureAndJointConclusion()
    {
        var token = TestContext.Current.CancellationToken;
        var first = await Study(3, token);
        var second = await Study(5, token);
        Assert.NotEqual(first.Id, second.Id);
        Assert.NotEqual(first.Report.Structure.Configuration, second.Report.Structure.Configuration);
        var previous = await Study(7, token, legacyOnly: true);
        var comparisons = await Study(9, token, legacyOnly: true, v7: first.Report);
        var outcomes = await Study(11, token, legacyOnly: true, v7: first.Report with { Utility = null });
        var withoutDirections = await Study(3, token, withoutDirections: true);
        var runs = new[] { first, second, previous, outcomes, comparisons, withoutDirections };
        await using var db = new ResearchDb(OwnerConnection);
        var before = await db.TechnicalResults.AsNoTracking().OrderBy(r => r.RunId).Select(r => r.Report).ToArrayAsync(token);
        var entries = await db.ResearchChanges.AsNoTracking().Select(r => r.State).ToArrayAsync(token);
        var snapshots = await db.ResearchParameters.AsNoTracking().ToArrayAsync(token);
        foreach (var text in before.Concat(entries).Append(JsonSerializer.Serialize(snapshots)))
        {
            foreach (var key in new[] { "reversals", "percentZones", "atrZones", "multiplier", "window" })
            {
                Assert.DoesNotContain("\"" + key + "\"", text, StringComparison.OrdinalIgnoreCase);
            }
        }
        Assert.Equal(6, before.Length);
        var expired = await CheckArchive(runs, 3, null, token);
        await CheckArchive(runs, 7, expired, token);
        Assert.Equal(before, await db.TechnicalResults.AsNoTracking().OrderBy(r => r.RunId).Select(r => r.Report).ToArrayAsync(token));
        Assert.Equal(entries.Length, await db.ResearchChanges.CountAsync(token));
    }

    private static StructureOptions Options(int window) => new()
    {
        Window = window, Period = 2, Multiplier = 1, Scales = ["D1", "H4", "H1", "M15"],
        PercentZones = [0.5m, 1], AtrZones = [0.25m, 0.5m], Depths = [0.5m, 1, 2, 3, 5], Horizons = [4, 12, 24], BounceDistances = [0.5m, 1],
        Continuations = [0.5m, 1], Costs = [new(1, 1), new(2, 1), new(1, 2)], Reversals = [0.5m, 1, 2, 3, 5],
    };

    private async Task<(string Id, TechnicalReport Report)> Study(int window, CancellationToken token, bool legacyOnly = false, TechnicalReport? v7 = null, bool withoutDirections = false)
    {
        var store = Stores();
        var history = Stores();
        using var log = new ResearchJournal(new LoggerConfiguration());
        var exchange = new SimulatedMinutes();
        var loader = history.Loader(exchange, null);
        var access = new HistoryAccess(history.Reader, history.Pages, exchange, loader, store.Research);
        var source = new MarketSource(exchange, store.Market, history.Reader, loader);
        var options = Options(v7 == null ? window : 3);
        var mcp = new MarketMcp(new NewsSource(null, NewsFixture.Limits), source, store.Research, store.News, log, options);
        var sample = withoutDirections ? 13 : window;
        var start = DateTimeOffset.UnixEpoch.AddDays(60 + sample);
        var form = new Conditions("ATOMUSDT", "LONG", start, start.AddHours(6), 50, 500, 5, 50, 10, 10, 20);
        var run = (await store.Research.Create("flow" + sample, JsonSerializer.SerializeToElement(1), form, _ => Task.FromResult("v"),
            owner: "owner", profile: Guid.NewGuid(), token: token)).Run!;
        if (window == 5)
        {
            // Исправление пришло в импорт раньше исходной публикации.
            var correction = new Minute(form.Symbol, start.ToUnixTimeMilliseconds(), start.ToUnixTimeMilliseconds() + 60000,
                start.AddHours(3).ToUnixTimeMilliseconds(), 100, 150, 99, 150, 1, ResearchContract.Source);
            await history.Importer.Import([JsonSerializer.Serialize(correction)], token);
        }
        foreach (var symbol in run.Instruments())
        {
            await history.Importer.Import(Enumerable.Range(0, 360).Select(i =>
            {
                var t = start.ToUnixTimeMilliseconds() + i * 60000L;
                var price = 100 + (i / 15 % 3) * 2;
                return JsonSerializer.Serialize(new Minute(symbol, t, t + 60000, t + 60000,
                    price, price + 1, price - 1, price, 1, ResearchContract.Source));
            }), token);
        }
        var pinned = ComparisonPolicy.Pin(run with { DataVersion = (await history.Reader.Revision(token)) + "-pin" },
            options, DateTimeOffset.UtcNow);
        run = (await store.Research.Change(run, pinned with { Session = "session" }, token))!;
        Assert.False(run.Comparison!.Exposed);
        var generation = 1;
        var session = "session";
        async Task<string> Call(string name, object arguments)
        {
            var reply = await ResearchMcp.Invoke(run.Id, generation, session, JsonSerializer.SerializeToElement(new
            {
                method = "tools/call", id = 1, @params = new { name, arguments },
            }), store.Research, store.News, log, access, mcp, token);
            var body = JsonSerializer.SerializeToElement(Assert.IsAssignableFrom<IValueHttpResult>(reply).Value);
            return body.TryGetProperty("error", out _) ? "error" :
                body.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!;
        }
        var context = JsonDocument.Parse(await Call("context", new { })).RootElement;
        await Call("progress", new { contextHash = context.GetProperty("contextHash"), message = ResearchContract.Confirmed });
        var report = JsonDocument.Parse(await Call("market", new { })).RootElement;
        var choices = report.GetProperty("cells").EnumerateArray().Select(c =>
            c.GetProperty("key").GetString() + ":" + (c.GetProperty("count").GetInt32() == 0 ? "empty" : "limited")).ToArray();
        Assert.Equal("accepted", await Call("submitMarket", new { digest = report.GetProperty("digest"), choices }));
        var directory = JsonDocument.Parse(await Call("context", new { })).RootElement;
        var events = JsonDocument.Parse(await Call("events", new
        {
            sources = directory.GetProperty("sources"), selection = directory.GetProperty("selection"),
        })).RootElement;
        Assert.Equal("error", await Call("submitEvents", new { digest = "wrong", conclusion = "insufficient" }));
        Assert.Equal("error", await Call("technical", new { }));
        Assert.Equal("accepted", await Call("submitEvents", new { digest = events.GetProperty("digest"), conclusion = "insufficient" }));
        if (legacyOnly)
        {
            var pending = (await store.Research.Read(run.Id, token))!;
            var series = await source.Structure(pending, options, _ => Task.CompletedTask, token);
            var prior = new TechnicalReport(series with { Rules = "structure-1", Configuration = "old-fingerprint" },
                true, "Сохранённое исследование v5");
            var json = JsonSerializer.Serialize(prior, ResearchProtocol.Json);
            Assert.DoesNotContain("episodes", json);
            if (v7 is { Utility: null })
            {
                prior = v7 with { Structure = v7.Structure with { Run = run.Id, Configuration = "v6-fingerprint" },
                    Conclusion = "Сохранённое исследование v6" };
                json = JsonSerializer.Serialize(prior, ResearchProtocol.Json);
            }
            else if (v7 != null)
            {
                prior = v7 with { Structure = v7.Structure with { Run = run.Id, Configuration = "v7-fingerprint" },
                    Conclusion = "Сохранённое исследование v7" };
                var savedV7 = JsonSerializer.SerializeToNode(prior, ResearchProtocol.Json)!;
                foreach (var inventory in savedV7["utility"]!["inventory"]!.AsObject())
                {
                    foreach (var feature in inventory.Value!["features"]!.AsArray())
                    {
                        feature!.AsObject().Remove("extraRsi");
                    }
                }
                json = savedV7.ToJsonString();
                Assert.DoesNotContain("extraRsi", json);
                prior = TechnicalReport.Decode(json);
            }
            Assert.True(await store.Research.AcceptTechnical(pending, json, token));
            var stored = (await store.Research.Read(run.Id, token))!;
            var version = v7 == null ? "v5-structure" : v7.Utility == null ? "v6-outcomes" : "v7-comparisons";
            var done = stored with { ApiVersion = version, Probe = false, Conclusion = prior.Conclusion };
            Assert.NotNull(await store.Research.Change(stored, done.Finish(ResearchStatus.MarketReady), token));
            return (run.Id, prior);
        }
        var savedWidths = options.PercentZones;
        options.PercentZones = [2];
        Assert.Equal("error", await Call("technical", new { }));
        Assert.Null((await store.Research.Read(run.Id, token))!.TechnicalDigest);
        options.PercentZones = savedWidths;
        var summary = await Call("technical", new { });
        Assert.Equal(summary, await Call("technical", new { }));
        var data = JsonDocument.Parse(summary).RootElement;
        Assert.Equal(run.Id, data.GetProperty("run").GetString());
        Assert.True(data.GetProperty("newsGap").GetBoolean());
        var detail = JsonDocument.Parse(await Call("technical", new { scale = "M15", offset = 0 })).RootElement;
        var utility = data.GetProperty("utility");
        Assert.Equal(run.Comparison!.Request, utility.GetProperty("card").GetProperty("request").GetString());
        Assert.Equal(0, utility.GetProperty("candidates").GetInt32());
        Assert.NotEmpty(detail.GetProperty("utility").GetProperty("rows").EnumerateArray());
        Assert.Equal(100, detail.GetProperty("samples")[0].GetProperty("bar").GetProperty("close").GetDecimal());
        var outcomes = data.GetProperty("outcomes").EnumerateArray().Single(x => x.GetProperty("scale").GetString() == "M15");
        Assert.True(outcomes.GetProperty("depths").GetInt32() > 0);
        Assert.True(outcomes.GetProperty("bounces").GetInt32() > 0);
        foreach (var key in new[] { "depths", "bounces", "exits", "matrix", "comparisons", "rates", "links" })
        {
            Assert.Equal(Math.Min(20, outcomes.GetProperty(key).GetInt32()), detail.GetProperty(key).GetArrayLength());
        }
        var digest = data.GetProperty("digest").GetString()!;
        var conclusion = data.GetProperty("conclusion").GetString()!;
        Assert.Contains("неполное", conclusion);
        Assert.Contains("BTCUSDT", conclusion);
        Assert.Contains("M15", conclusion);
        Assert.Equal("error", await Call("submitTechnical", new { digest = "wrong", conclusion }));
        Assert.Equal("error", await Call("submitTechnical", new { digest, conclusion = "other" }));
        Assert.Equal("accepted", await Call("submitTechnical", new { digest, conclusion }));
        var preliminary = (await store.Research.Read(run.Id, token))!;
        Assert.Equal(ResearchStatus.Error, ResearchTransitions.Transition(preliminary, new(CoordinatorStatus.Done)).State);
        async Task Recover(Research before)
        {
            var resumed = await Restart(before, store, log, token);
            var stale = await ResearchMcp.Invoke(run.Id, generation, session, JsonSerializer.SerializeToElement(new
            {
                method = "tools/call", id = 1, @params = new { name = "statistics", arguments = new { } },
            }), store.Research, store.News, log, access, mcp, token);
            Assert.Equal(404, Assert.IsAssignableFrom<IStatusCodeHttpResult>(stale).StatusCode);
            generation = resumed.Generation;
            session = resumed.Session!;
            var restored = JsonSerializer.Deserialize<JsonElement>(await Call("context", new { }));
            await Call("progress", new { contextHash = restored.GetProperty("contextHash"), message = ResearchContract.Confirmed });
        }
        if (window == 5)
        {
            await Recover(preliminary);
        }
        var stats = JsonSerializer.Deserialize<JsonElement>(await Call("statistics", new { }));
        if (window == 5)
        {
            var calculated = (await Stores().Research.Read(run.Id, token))!;
            Assert.Null(calculated.Snapshot().Statistics);
            await Recover(calculated);
            Assert.Equal(stats.GetRawText(), await Call("statistics", new { }));
            var proposal = new { proposal = "Другой порог после просмотра" };
            stats = JsonSerializer.Deserialize<JsonElement>(await Call("statistics", proposal));
            Assert.Equal(stats.GetRawText(), await Call("statistics", proposal));
            Assert.Single((await Stores().Research.Read(run.Id, token))!.Explorations!);
        }
        var manifest = stats.GetProperty("manifest").GetString();
        Assert.Equal(run.Id, stats.GetProperty("run").GetString());
        Assert.Equal(stats.GetProperty("count").GetInt32(), stats.GetProperty("counts")[3].GetInt32());
        Assert.Equal(20, stats.GetProperty("rows").GetArrayLength());
        Assert.Equal(manifest, JsonSerializer.Deserialize<JsonElement>(await Call("statistics", new { offset = 20 })).GetProperty("manifest").GetString());
        var directions = new[] { new { card = -1, question = "Сравнить режимы", reason = "Мало групп ATOMUSDT",
            conflicts = "Неполное покрытие событий", limits = "Только период подбора", revisit = "После накопления данных" } };
        Assert.Equal("error", await Call("submitStatistics", new { manifest = "wrong", explanation = "Тест", directions }));
        Assert.Equal("error", await Call("submitStatistics", new { manifest, explanation = "Тест", directions, count = 0 }));
        if (withoutDirections)
        {
            directions = [];
        }
        var answer = new { manifest, explanation = "Мало данных для сравнения", directions };
        Assert.Equal("accepted", await Call("submitStatistics", answer));
        Assert.Equal("accepted", await Call("submitStatistics", answer));
        var latest = (await store.Research.Read(run.Id, token))!;
        Assert.Equal(1, latest.Statistics!.Attempt);
        Assert.NotNull(MarketMcp.Stored(latest));
        Assert.Null(MarketMcp.Stored(latest with { Id = "foreign" }));
        Assert.Null(MarketMcp.Stored(latest with { DataVersion = "later" }));
        Assert.Null(MarketMcp.Stored(latest with { Statistics = latest.Statistics with { Digest = "tampered" } }));
        Assert.Null(await TechnicalArchive.Ready(run.Id, "other", store.Research, token));
        var final = ResearchTransitions.Transition(latest, new(CoordinatorStatus.Done));
        Assert.Equal(ResearchStatus.MarketReady, final.State);
        await store.Research.Change(latest, final, token);
        Assert.Null(await TechnicalArchive.Ready(run.Id, "other", store.Research, token));
        var saved = await Stores().Research.Technical(run.Id, digest, token);
        Assert.NotNull(saved);
        Assert.DoesNotContain("percentZones", saved);
        Assert.DoesNotContain("multiplier", saved);
        var accepted = TechnicalReport.Decode(saved);
        Assert.NotNull(accepted.Episodes);
        Assert.Equal(conclusion, accepted.Conclusion);
        Assert.NotNull(accepted.Utility);
        Assert.Equal(accepted.Utility.Anchors.Length, accepted.Utility.Inventory.Values.Sum(v => v.Features.Length));
        var v6 = accepted with { Utility = null };
        Assert.Null(TechnicalReport.Decode(JsonSerializer.Serialize(v6, ResearchProtocol.Json)).Utility);
        var legacy = accepted with { Episodes = null, Utility = null, Structure = accepted.Structure with { Rules = "structure-1" } };
        var legacyJson = JsonSerializer.Serialize(legacy, ResearchProtocol.Json);
        Assert.DoesNotContain("episodes", legacyJson);
        Assert.Null(TechnicalReport.Decode(legacyJson).Episodes);
        var budget = new CandleBudget();
        budget.Update(64000000, 100);
        using var cache = new CandleCache(budget, token);
        var cached = Stores(cache: cache);
        var cachedSource = new MarketSource(exchange, cached.Market, cached.Reader, cached.Loader(exchange, null));
        var replay = await cachedSource.Structure(final, options, _ => Task.CompletedTask, token);
        Assert.Equal(JsonSerializer.Serialize(accepted.Structure), JsonSerializer.Serialize(replay));
        Assert.All(replay.Scales, s => Assert.Contains("ранний контекст", s.Warning));
        foreach (var reader in new[] { source, cachedSource })
        {
            var shorter = final with { Conditions = form with { End = start.AddHours(2) } };
            var prefix = await reader.Structure(shorter, options, _ => Task.CompletedTask, token);
            var quarters = prefix.Scales.Single(s => s.Name == "M15").Samples;
            Assert.NotEmpty(quarters);
            Assert.Equal(101, quarters[0].Bar.High);
            foreach (var scale in prefix.Scales)
            {
                var longer = replay.Scales.Single(s => s.Name == scale.Name);
                Assert.Equal(scale.Samples, longer.Samples.Take(scale.Samples.Length));
            }
        }
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(token);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => source.Structure(final, options,
            _ => cancel.CancelAsync(), cancel.Token));
        var fullNews = new NewsAnalysis.Report(replay.Start, replay.End,
            [new("example", "complete", replay.Start, replay.End)], [], "sample");
        var marketData = JsonSerializer.Deserialize<MarketAnalysis.Report>((await store.Research.Calculation(run.Id, token))!,
            ResearchProtocol.Json)!;
        var fullReplay = await source.Structure(final with { NewsConclusion = "complete", NewsDigest = "other" },
            options, _ => Task.CompletedTask, token);
        var full = TechnicalReport.Compose(fullReplay, marketData, fullNews, "test");
        Assert.False(full.NewsGap);
        var reproduced = await Outcomes.Analyze(replay, fullNews, options, _ => Task.CompletedTask, token);
        Assert.Equal(JsonSerializer.Serialize(accepted.Episodes), JsonSerializer.Serialize(reproduced));
        Assert.Equal(JsonSerializer.Serialize(accepted.Structure), JsonSerializer.Serialize(full.Structure));
        var price = new Minute(form.Symbol, start.ToUnixTimeMilliseconds(), start.ToUnixTimeMilliseconds() + 60000,
            start.AddHours(3).ToUnixTimeMilliseconds(), 100, 150, 99, 150, 1, ResearchContract.Source);
        await history.Importer.Import([JsonSerializer.Serialize(price)], token);
        var latestVersion = (await history.Reader.Revision(token)) + "-pin";
        var revised = await source.Structure(final with { DataVersion = latestVersion }, options, _ => Task.CompletedTask, token);
        Assert.NotEqual(replay.Revision, revised.Revision);
        foreach (var series in replay.Scales)
        {
            var next = revised.Scales.Single(s => s.Name == series.Name);
            Assert.Equal(series.Samples, next.Samples);
        }
        options.Reversals = [20];
        var higher = await source.Structure(final, options, _ => Task.CompletedTask, token);
        Assert.NotEqual(replay.Configuration, higher.Configuration);
        Assert.DoesNotContain(higher.Scales.SelectMany(s => s.Legs), l => l.Rule.StartsWith('r'));
        options.Window = 7;
        var changed = await cachedSource.Structure(final, options, _ => Task.CompletedTask, token);
        Assert.NotEqual(replay.Configuration, changed.Configuration);
        Assert.NotEmpty(replay.Scales.Single(s => s.Name == "M15").Points);
        Assert.Empty(changed.Scales.Single(s => s.Name == "M15").Points);
        Assert.Equal(saved, await Stores().Research.Technical(run.Id, digest, token));
        return (run.Id, accepted);
    }
}
