using Simulator.Application.Storage.Repositories;
using System.Diagnostics;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Simulator.WebApi.Extensions;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Simulator.Contracts.Studies;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Simulator.Application.Studies;
using Simulator.WebApi.Configuration;
using Simulator.WebApi.Integrations;
using Xunit;
using Simulator.Application.Storage.CandleHistory;
using Simulator.Persistence.Database;
using Simulator.Application.Storage.News;

namespace Simulator.Postgres.Tests;

public sealed class NewsCacheTests : TestDatabase
{
    [Fact]
    public async Task EarlierFactReplacesWarmDayAndLaterDuplicateLeavesItIntact()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = Stores();
        var budget = new CandleBudget();
        budget.Update(1000000, 50);
        var cache = new NewsCache(store.Archive, budget, Options(true), ct);
        var direct = new NewsCache(store.Archive, new CandleBudget(), Options(false), ct);
        var item = new Publication("Fed", "https://example.org/news", "Title", "Release", "Fed", 1);
        var id = ResearchProtocol.Hash(JsonSerializer.Serialize(item, ResearchProtocol.Json));
        var later = new NewsDay.Claim(id, id, "Fed", "later", "topic", "event", 1, 3, null, false);
        var early = later with { Available = 2, Action = "earlier" };
        async Task RecordAndReadAsync(NewsDay.Claim fact, long epoch, NewsDay.Claim expected)
        {
            var selection = await store.News.SelectNewsAsync("ETHUSDT", ct);
            var channel = selection.Channels.Single(x => x.Id == "Fed");
            Assert.Equal(epoch, await cache.RecordAsync(selection, channel,
                new([new(id, item, 1, 1, "test")], [fact, later], []), ct));
            selection = await store.News.SelectNewsAsync("ETHUSDT", ct);
            channel = selection.Channels.Single(x => x.Id == "Fed");
            Assert.Equal(epoch, channel.Epoch);
            foreach (var reader in new[] { direct, cache, cache })
            {
                var day = await reader.ReadAsync(selection, channel, 0, ct);
                Assert.Equal(expected, Assert.Single(day!.Facts));
            }
        }

        await RecordAndReadAsync(later, 2, later);
        await RecordAndReadAsync(early, 3, early);
        await RecordAndReadAsync(later, 3, early);
    }

    private TestStores SingleConnectionStore() => new(new Npgsql.NpgsqlConnectionStringBuilder(Connection)
    {
        MaxPoolSize = 1, Timeout = 2,
    }.ConnectionString);

    [Fact]
    public async Task CachedIntervalsMatchDirectReadAfterPartialConflictAndError()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = Stores();
        var budget = new CandleBudget();
        budget.Update(1000000, 50);
        var cache = new NewsCache(store.Archive, budget, Options(true), ct);
        var direct = new NewsCache(store.Archive, new CandleBudget(), Options(false), ct);
        var selection = await store.News.SelectNewsAsync("ETHUSDT", ct);
        var fed = selection.Channels.Single(x => x.Id == "Fed");
        var a = new NewsDay.Scan(1, 10, 10, 11, true, "ok", 1, 1);
        var b = a with { From = 2 };
        var c = a with { From = 3 };
        Assert.Equal(1L, await cache.RecordAsync(selection, fed, new([], [], [a]), ct));
        selection = await store.News.SelectNewsAsync("ETHUSDT", ct);
        fed = selection.Channels.Single(x => x.Id == "Fed");
        Assert.Single((await cache.ReadAsync(selection, fed, 0, ct))!.Coverage);
        Assert.Equal(3L, await cache.RecordAsync(selection, fed, new([], [], [a, b, b, c]), ct));
        selection = await store.News.SelectNewsAsync("ETHUSDT", ct);
        fed = selection.Channels.Single(x => x.Id == "Fed");
        Assert.Equal(3L, fed.Epoch);
        Assert.Equal(new[] { a, b, c }, (await cache.ReadAsync(selection, fed, 0, ct))!.Coverage);
        await Assert.ThrowsAsync<Npgsql.PostgresException>(() => cache.RecordAsync(selection, fed,
            new([], [], [a with { From = 4 }, b with { Items = -1 }]), ct));
        foreach (var source in new[] { cache, direct })
        {
            Assert.Equal(new[] { a, b, c }, (await source.ReadAsync(selection, fed, 0, ct))!.Coverage);
        }
    }

    [Fact]
    public async Task CancellingFirstReaderLeavesOneSharedDirectRead()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = SingleConnectionStore();
        var selection = await store.News.SelectNewsAsync("ETHUSDT", ct);
        var channel = selection.Channels.Single(x => x.Id == "Fed");
        var budget = new CandleBudget();
        budget.Update(4, 50);
        Assert.Equal(1, budget.Limit);
        var cache = new NewsCache(store.Archive, budget, Options(true), ct);
        using var first = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Task<NewsDay?> remaining;
        // Hold the only connection until both readers have joined the same load.
        await using (var db = store.Contexts.Open())
        {
            await db.Database.OpenConnectionAsync(ct);
            var pending = cache.ReadAsync(selection, channel, 0, first.Token);
            remaining = cache.ReadAsync(selection, channel, 0, ct);
            Assert.Equal(1, cache.Waits);
            await first.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        }
        Assert.NotNull(await remaining);
        Assert.Equal(1, cache.BlockReads);
        Assert.Equal(1, cache.DirectReads);
        Assert.Equal(0, cache.ActiveDirect);
        Assert.Equal(0, budget.Memory.Weight);
    }

    [Fact]
    public async Task DirectQueueReturnsConnectionAndRejectsChangedEpoch()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = SingleConnectionStore();
        var selection = await store.News.SelectNewsAsync("ETHUSDT", ct);
        var channel = selection.Channels.Single(x => x.Id == "Fed");
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var lane = new SemaphoreSlim(0, 1);
        async Task EnterDirectAsync(CancellationToken token)
        {
            waiting.SetResult();
            await lane.WaitAsync(token);
        }

        var pending = store.Archive.ReadDayAsync(channel.Revision, channel.Epoch, 0,
            bytes => bytes <= 1, EnterDirectAsync, ct);
        try
        {
            await Task.WhenAny(waiting.Task, pending).WaitAsync(TimeSpan.FromSeconds(10), ct);
            Assert.False(pending.IsCompleted);
            await using var probe = store.Contexts.Open();
            Assert.Equal(1, await probe.Database.SqlQuery<int>($"SELECT 1 AS \"Value\"").SingleAsync(ct));
            Assert.NotNull(await store.Archive.RecordDayAsync(channel.Revision, selection.Generation,
                new([], [], [new(0, 10, 20, 30, false, "gap", 1, 0)]), ct));
        }
        finally
        {
            lane.Release();
        }
        Assert.Null(await pending);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task RepeatedFeedItemRetainsFirstObservationRegardlessOfCommitOrder(bool enabled, bool reversed)
    {
        var ct = TestContext.Current.CancellationToken;
        var store = Stores();
        var budget = new CandleBudget();
        budget.Update(400000, 50);
        var cache = new NewsCache(store.Archive, budget, Options(enabled), ct);
        const long first = 100;
        const long day = 14 * NewsDay.Width;
        const long repeat = day + 50;
        var item = new Publication("Fed", "https://www.federalreserve.gov/news", "Release", "Release", "Fed", 20);
        var id = ResearchProtocol.Hash(JsonSerializer.Serialize(item, ResearchProtocol.Json));
        async Task Record(long at)
        {
            var selection = await store.News.SelectNewsAsync("ETHUSDT", ct);
            var channel = selection.Channels.Single(x => x.Id == "Fed");
            Assert.NotNull(await cache.RecordAsync(selection, channel, new(
                [new(id, item, at, at, "test")], [new(id, id, channel.Publisher, item.Title, channel.Topic,
                    "Сообщение", 20, at, null, false)], []), ct));
        }
        await Record(reversed ? repeat : first);
        await Record(reversed ? first : repeat);
        var selected = await store.News.SelectNewsAsync("ETHUSDT", ct);
        var fed = selected.Channels.Single(x => x.Id == "Fed");
        var early = await cache.RangeAsync(selected, fed, 0, first + 1, ct);
        Assert.Equal(first, Assert.Single(early!.Versions).Available);
        Assert.Equal(first, Assert.Single(early.Facts).Available);
        var later = await cache.RangeAsync(selected, fed, day - 7 * NewsDay.Width, day + NewsDay.Width, ct);
        Assert.Empty(NewsAnalysis.Select([.. later!.Versions], ["Fed"], "ETHUSDT", day, day + NewsDay.Width));
        Assert.Empty(later.Versions);
        Assert.Empty(later.Facts);
        await using var db = new ResearchDb(OwnerConnection);
        await SupplyChannelAsync(db, "Fed", row => row["topic"] = "different", ct);
        await SupplyChannelAsync(db, "Fed", row => row["checked_at"] = "2024-01-02T00:00:00Z", ct);
        await Record(repeat);
        var changed = await store.News.SelectNewsAsync("ETHUSDT", ct);
        var current = changed.Channels.Single(x => x.Id == "Fed");
        Assert.NotEqual(fed.Revision, current.Revision);
        var fresh = await cache.RangeAsync(changed, current, day, repeat + 1, ct);
        Assert.Equal(repeat, Assert.Single(fresh!.Versions).Observed);
        Assert.Equal(repeat, Assert.Single(fresh.Facts).Available);
    }

    [Fact]
    public void OnlyTheSingletonArchiveCallsThePublicBlockAdapter()
    {
        var services = new ServiceCollection();
        services.AddMarketData();
        var registration = Assert.Single(services, x => x.ServiceType == typeof(INewsArchive));
        Assert.Equal(ServiceLifetime.Singleton, registration.Lifetime);
        Assert.DoesNotContain(services, x => x.ServiceType == typeof(NewsCache));
        const BindingFlags members = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic |
            BindingFlags.Public | BindingFlags.DeclaredOnly;
        Assert.Contains(typeof(NewsSource).GetConstructors(members).Single().GetParameters(),
            x => x.ParameterType == typeof(INewsArchive));

        // Check compiled Web API references, including async state machines, without a source checkout in CI.
        var api = typeof(NewsCache).Assembly;
        Assert.DoesNotContain(api.GetReferencedAssemblies(), reference => reference.Name == "Simulator.Persistence");
        Assert.DoesNotContain(typeof(INewsStorage).Assembly.GetReferencedAssemblies(), reference =>
            reference.Name == "Simulator.Persistence" || reference.Name!.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal) ||
            reference.Name.StartsWith("Npgsql", StringComparison.Ordinal));
        using var stream = File.OpenRead(api.Location);
        using var image = new PEReader(stream);
        var reader = image.GetMetadataReader();
        string[] expected = [nameof(INewsStorage.NewsDaysAsync), nameof(INewsStorage.NewsEpochAsync),
            nameof(INewsStorage.ReadDayAsync), nameof(INewsStorage.RecordDayAsync)];
        var calls = reader.MemberReferences.Where(handle =>
            expected.Contains(reader.GetString(reader.GetMemberReference(handle).Name)))
            .Select(handle => MetadataTokens.GetToken(handle)).Where(token =>
                api.ManifestModule.ResolveMethod(token)?.DeclaringType == typeof(INewsStorage)).ToArray();
        Assert.Equal(expected.Length, calls.Length);
        foreach (var type in api.GetTypes())
        {
            var owner = type;
            while (owner.DeclaringType != null)
            {
                owner = owner.DeclaringType;
            }
            if (owner == typeof(NewsCache))
            {
                continue;
            }
            foreach (var method in type.GetMethods(members).Cast<MethodBase>().Concat(type.GetConstructors(members)))
            {
                if (method.GetMethodBody()?.GetILAsByteArray() is { } il)
                {
                    foreach (var token in calls)
                    {
                        Assert.True(il.AsSpan().IndexOf(BitConverter.GetBytes(token)) < 0, $"{type}.{method.Name}");
                    }
                }
            }
        }
    }

    [Fact]
    public async Task OversizeDaysUseOneDirectReaderWhileCandlesHoldTheBudget()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = new ResearchDb(OwnerConnection);
        await db.Database.ExecuteSqlRawAsync("""
            UPDATE news_channels SET automatic=true,verification='verified',proof='test',checked_at=now() WHERE id='Fed'
            """, ct);
        var store = Stores();
        var selection = await store.News.SelectNewsAsync("ETHUSDT", ct);
        var channel = selection.Channels.Single(x => x.Id == "Fed");
        var budget = new CandleBudget();
        budget.Update(400000, 50);
        var cache = new NewsCache(store.Archive, budget, Options(true), ct);
        var writer = new NewsCache(store.Archive, budget, Options(false), ct);
        var rows = Enumerable.Range(0, 8).Select(i =>
        {
            var time = NewsDay.Width * i + 1;
            var item = new Publication("Fed", $"https://example.org/{i}", "release", new string('a', 60000), "Fed", time);
            var id = ResearchProtocol.Hash(JsonSerializer.Serialize(item, ResearchProtocol.Json));
            return new Publication.Revision(id, item, time, time, "test");
        }).ToArray();
        Assert.NotNull(await writer.RecordAsync(selection, channel, new([.. rows], [], []), ct));
        var selected = await store.News.SelectNewsAsync("ETHUSDT", ct);
        var current = selected.Channels.Single(x => x.Id == "Fed");
        using var candles = new CandleCache(budget, ct);
        var key = new BlockKey("ETHUSDT", 1, 0, 1);
        var complete = new TaskCompletionSource<CandleBlock?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = candles.Read(key, 50000, token => new(complete.Task.WaitAsync(token)), ct);
        try
        {
            Assert.Equal(50000, budget.Memory.Pending);
            var read = await Task.WhenAll(rows.Select(x => cache.ReadAsync(selected, current, NewsDay.Start(x.Available), ct)));
            Assert.Equal(rows.Select(x => x.Id), read.Select(day => Assert.Single(day!.Versions).Id));
            Assert.Equal((long)rows.Length, cache.DirectReads);
            var small = await cache.ReadAsync(selected, current, rows.Length * NewsDay.Width, ct);
            Assert.NotNull(small);
            Assert.Empty(small.Versions);
            Assert.Same(small, await cache.ReadAsync(selected, current, rows.Length * NewsDay.Width, ct));
            Assert.Equal(1, cache.PeakDirect);
            Assert.Equal(0, cache.Reservations);
            Assert.Equal(50000 + small.Weight, budget.Memory.Weight);
            TestContext.Current.SendDiagnosticMessage($"Shared weight={budget.Memory.Weight}, pending={budget.Memory.Pending}, " +
                $"peak direct={cache.PeakDirect}, process working set={Environment.WorkingSet}");
        }
        finally
        {
            complete.TrySetResult(new(key, [], [], 50000));
            await pending;
        }
        Assert.Equal(0, budget.Memory.Pending);
        Assert.Contains(key, candles.Keys);
    }

    [Fact]
    public void RangeQueriesKeepHolesAndExcludeExpiredOrPartialScans()
    {
        var day = new NewsDay([], [], [
            new(0, 20, 20, 200, true, "left", 1, 2),
            new(15, 25, 25, 200, true, "overlap", 1, 1),
            new(25, 30, 30, 100, true, "expired", 1, 1),
            new(30, 35, 35, 200, false, "gap", 1, 1),
            new(35, 50, 50, 200, true, "middle", 1, 0),
            new(60, 90, 90, 200, true, "right", 1, 0)]);
        Assert.Equal(new (long, long)[] { (25, 35), (50, 60) }, NewsSource.Missing(day, 10, 70, 100));
    }

    private sealed class ControlledFeed : HttpMessageHandler
    {
        internal int Calls;
        internal bool Stall;
        internal const string Body = """
            <rss><channel><title>Test</title>
            <item><title>One</title><link>https://www.federalreserve.gov/one</link></item>
            <item><title>Two</title><link>https://www.federalreserve.gov/two</link></item>
            </channel></rss>
            """;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Interlocked.Increment(ref Calls);
            if (Stall)
            {
                await Task.Delay(Timeout.Infinite, token);
            }
            return new(System.Net.HttpStatusCode.OK) { Content = new StringContent(Body) };
        }
    }

    [Fact]
    public async Task ConfiguredClientHonorsBothDeadlinesResponseSizeAndItemLimit()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = new ResearchDb(OwnerConnection);
        await db.Database.ExecuteSqlRawAsync("UPDATE news_channels SET enabled=false WHERE id<>'Fed'", ct);
        var store = Stores();
        var bytes = System.Text.Encoding.UTF8.GetByteCount(ControlledFeed.Body);
        async Task<string> Run(int responseBytes, int items, int hours, int seconds, bool stall)
        {
            var config = new ConfigurationBuilder().AddJsonFile(Fixture.Settings)
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["News:RequestSeconds"] = "1", ["News:OperationSeconds"] = seconds.ToString(),
                    ["News:ResponseBytes"] = responseBytes.ToString(), ["News:Items"] = items.ToString(),
                    ["News:ModelItems"] = "1", ["News:ContextHours"] = hours.ToString(),
                }).Build();
            var limits = config.GetRequiredSection("News").Get<NewsOptions>()!;
            Assert.True(limits.Valid);
            var handler = new ControlledFeed { Stall = stall };
            var services = new ServiceCollection();
            services.AddSingleton(limits);
            services.AddMarketData();
            services.AddHttpClient("news").ConfigurePrimaryHttpMessageHandler(() => handler);
            await using var provider = services.BuildServiceProvider();
            var cache = new NewsCache(store.Archive, new CandleBudget(), limits, ct);
            var source = new NewsSource(provider.GetRequiredService<IHttpClientFactory>(), limits, cache);
            Assert.Equal(hours * 3600000L, source.Context);
            var selection = await store.News.SelectNewsAsync("ETHUSDT", ct);
            var result = Assert.Single(await source.AcquireAsync(selection, 1, 5000, ct));
            Assert.Equal(1, handler.Calls);
            return result.Status;
        }
        Assert.Contains("материалов 0", await Run(bytes - 1, 2, 72, 10, false));
        Assert.Contains("ограничена числом материалов", await Run(bytes, 1, 72, 10, false));
        Assert.Contains("материалов 2", await Run(bytes, 2, 168, 10, false));
        Assert.Contains("Истёк срок запроса", await Run(bytes, 2, 72, 10, true));
        Assert.Contains("Истёк бюджет загрузки", await Run(bytes, 2, 168, 1, true));
    }

    private sealed class Observer<T>(Action<T> count) : IObserver<T>
    {
        public void OnNext(T value) => count(value);
        public void OnCompleted() { }
        public void OnError(Exception error) => throw error;
    }

    [Fact]
    public async Task TwoOwnersReuseOnlyPublicRowsAndCountExecutedCommands()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = new ResearchDb(OwnerConnection);
        await db.Database.ExecuteSqlRawAsync("""
            UPDATE news_channels SET automatic=false;
            UPDATE news_channels SET automatic=true,verification='verified',proof='test',checked_at=now() WHERE id='Fed'
            """, ct);
        var store = Stores();
        const long day = NewsDay.Width;
        var origin = new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var original = await store.News.SelectNewsAsync("ETHUSDT", ct);
        var fed = original.Channels.Single(x => x.Id == "Fed");
        var direct = new NewsCache(store.Archive, new CandleBudget(), Options(false), ct);
        foreach (var index in Enumerable.Range(0, 6))
        {
            var at = origin.ToUnixTimeMilliseconds() + day * index + 10;
            var item = new Publication("Fed", "https://www.federalreserve.gov/news/" + at, "release", "release", "Fed", at);
            var id = ResearchProtocol.Hash(JsonSerializer.Serialize(item, ResearchProtocol.Json));
            Assert.NotNull(await direct.RecordAsync(original, fed, new([new(id, item, at, at, "test")],
                [new(id, id, fed.Publisher, "release", fed.Topic, "Сообщение", at, at, null, false)],
                [new(at - 10, at - 10 + day, at, long.MaxValue, true, "test", 1, 1)]), ct));
        }

        var bobProfile = Guid.NewGuid();
        async Task<Research> Create(string owner, int offset)
        {
            var start = origin.AddDays(offset);
            var form = new Conditions("ETHUSDT", "LONG", start, start.AddDays(4), 50, 500, 5, 50, 10, 10, 20);
            return (await store.Research.Create(owner + offset, JsonSerializer.SerializeToElement(form), form, _ => Task.FromResult(owner),
                owner: owner, profile: owner == "bob-private" ? bobProfile : Guid.NewGuid(), token: ct)).Run!;
        }
        var alice = await Create("alice-private", 0);
        var bob = await Create("bob-private", 0);
        Assert.NotEqual(alice.Id, bob.Id);
        var database = db.Database.GetDbConnection().Database;
        var queries = 0;
        var payload = 0;
        var listener = new Observer<KeyValuePair<string, object?>>(pair =>
        {
            if (pair.Value is CommandExecutedEventData executed && executed.Command.Connection?.Database == database)
            {
                Interlocked.Increment(ref queries);
                // Чтение содержимого дня упорядочено. Перечень дней использует UNION ALL,
                // а оценка размера не сортирует строки. Псевдонимы таблиц выбирает провайдер.
                var sql = executed.Command.CommandText;
                if (sql.Contains("ORDER BY", StringComparison.Ordinal) && !sql.Contains("UNION ALL", StringComparison.Ordinal) &&
                    (sql.Contains("FROM news_evidence ", StringComparison.Ordinal) ||
                     sql.Contains("FROM news_facts ", StringComparison.Ordinal) ||
                     sql.Contains("FROM news_intervals ", StringComparison.Ordinal)))
                {
                    Interlocked.Increment(ref payload);
                }
            }
        });
        var sinks = new System.Collections.Concurrent.ConcurrentBag<IDisposable>();
        var all = DiagnosticListener.AllListeners.Subscribe(new Observer<DiagnosticListener>(d =>
        {
            if (d.Name == "Microsoft.EntityFrameworkCore")
            {
                sinks.Add(d.Subscribe(listener, name => name == RelationalEventId.CommandExecuted.Name));
            }
        }));
        using var feed = new DelayedFeed();
        feed.Resume.SetResult();
        async Task<(int Sql, int Data, string Body)> Measure(NewsCache cache, Research run, string label)
        {
            queries = payload = 0;
            var selected = await store.News.SelectNewsAsync(run.Conditions.Symbol, ct);
            var channel = selected.Channels.Single(x => x.Id == "Fed");
            var start = run.Conditions.Start.ToUnixTimeMilliseconds();
            var end = run.Conditions.End.ToUnixTimeMilliseconds();
            var source = new NewsSource(feed, NewsFixture.Limits, cache);
            var status = await source.CollectAsync(selected, channel, start, end, ct);
            Assert.Equal("Подтверждённый интервал архива", status.Status);
            var read = await cache.RangeAsync(selected, channel, start, end, ct);
            Assert.Equal(4, read!.Versions.Length);
            Assert.Equal(4, read.Facts.Length);
            Assert.Equal(4, read.Coverage.Length);
            var body = JsonSerializer.Serialize(read);
            Assert.DoesNotContain("private", body);
            Assert.DoesNotContain(run.Id, body);
            Assert.Equal(0, feed.Requests);
            TestContext.Current.SendDiagnosticMessage($"{label}: SQL={queries}, payload={payload}, HTTP={feed.Requests}");
            return (queries, payload, body);
        }
        try
        {
            var budget = new CandleBudget();
            budget.Update(1000000, 50);
            var cache = new NewsCache(store.Archive, budget, Options(true), ct);
            var off = await Measure(direct, bob, "off");
            var cold = await Measure(cache, alice, "cold");
            var warm = await Measure(cache, bob, "warm");
            Assert.NotNull(await store.Research.Change(bob, bob.Finish(ResearchStatus.Cancelled), ct));
            var other = await Create("bob-private", 2);
            Assert.NotEqual(other.Id, bob.Id);
            var partial = await Measure(cache, other, "partial");
            var baseline = await Measure(direct, other, "partial-off");
            Assert.Equal(off.Body, cold.Body);
            Assert.Equal(cold.Body, warm.Body);
            Assert.Equal(baseline.Body, partial.Body);
            Assert.True(warm.Sql < cold.Sql && partial.Sql < baseline.Sql);
            Assert.Equal(0, warm.Data);
            Assert.Equal(12, cold.Data);
            Assert.Equal(6, partial.Data);
            await store.Research.Change(alice, alice.Finish(ResearchStatus.Cancelled), ct);
            await store.Research.Change(other, other.Finish(ResearchStatus.Cancelled), ct);

            var history = Stores();
            foreach (var symbol in new[] { "ETHUSDT", "BTCUSDT" })
            {
                await history.Importer.Import(Enumerable.Range(0, 6 * 1440).Select(i =>
                {
                    var at = origin.ToUnixTimeMilliseconds() + i * 60000L;
                    return JsonSerializer.Serialize(new Minute(symbol, at, at + 60000, at + 60000, 100, 101, 99, 100, 1, ResearchContract.Source));
                }), ct);
            }

            async Task<(int Commands, string Body)> Study(NewsCache service, string owner, int offset, string mode)
            {
                var settings = NewsFixture.Limits;
                settings.CacheEnabled = service != direct;
                settings.ContextHours = 1;
                var source = new NewsSource(feed, settings, service);
                queries = payload = 0;
                var (run, response, before, after, _) = await NewsDeliveryProbe.ExerciseAsync(store, source,
                    origin.AddDays(offset).AddHours(1), origin.AddDays(offset + 4), owner, ct);
                var measured = payload;
                TestContext.Current.SendDiagnosticMessage($"MCP {mode}: SQL={queries}, payload={measured}, HTTP={after - before}");
                Assert.Equal(before, after);
                Assert.DoesNotContain(owner, response);
                var report = MarketMcp.ReadReport((await store.News.News(run.Id, ct))!);
                var model = JsonSerializer.Deserialize<JsonElement>(response);
                var first = model.GetProperty("observations")[0].GetProperty("phases")[0];
                Assert.Equal("Fed", first.GetProperty("source").GetString());
                Assert.Equal(report.Events[0].Fact.Versions[0].Id, first.GetProperty("version").GetString());
                Assert.Equal(report.Events[0].Fact.Phases[0].Confirmation!.Evidence, first.GetProperty("evidence").GetString());
                Assert.DoesNotContain("https:", response);
                var current = (await store.Research.Read(run.Id, ct))!;
                Assert.NotNull(await store.Research.Change(current, current.Finish(ResearchStatus.Cancelled), ct));
                return (measured, response);
            }
            var freshBudget = new CandleBudget();
            freshBudget.Update(1000000, 50);
            var service = new NewsCache(store.Archive, freshBudget, Options(true), ct);
            var disabled = await Study(direct, "alice-private", 0, "off");
            var initial = await Study(service, "alice-private", 0, "cold");
            var hit = await Study(service, "bob-private", 0, "warm");
            var overlap = await Study(service, "bob-private", 2, "partial");
            var comparison = await Study(direct, "bob-private", 2, "partial-off");
            Assert.Equal(disabled.Body, initial.Body);
            Assert.Equal(initial.Body, hit.Body);
            Assert.Equal(comparison.Body, overlap.Body);
            Assert.Equal(0, hit.Commands);
            Assert.True(initial.Commands > 0 && overlap.Commands > 0 && overlap.Commands < comparison.Commands);
        }
        finally
        {
            all.Dispose();
            foreach (var sink in sinks)
            {
                sink.Dispose();
            }
        }
    }

    [Fact]
    public async Task LateCoverageCanPreventAnotherFetchButCannotChangeHistoricalKnowledge()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = new ResearchDb(OwnerConnection);
        await db.Database.ExecuteSqlRawAsync("""
            UPDATE news_channels SET automatic=false;
            UPDATE news_channels SET automatic=true,verification='verified',proof='test',checked_at=now() WHERE id='Fed'
            """, ct);
        var store = Stores();
        var first = await store.News.SelectNewsAsync("ETHUSDT", ct);
        var cache = new NewsCache(store.Archive, new CandleBudget(), Options(false), ct);
        var fed = first.Channels.Single(x => x.Id == "Fed");
        Assert.NotNull(await cache.RecordAsync(first, fed,
            new([], [], [new(0, 100, 150, long.MaxValue, true, "test", 1, 0)]), ct));
        var selected = await store.News.SelectNewsAsync("ETHUSDT", ct);
        var channel = selected.Channels.Single(x => x.Id == "Fed");
        Assert.Empty((await cache.RangeAsync(selected, channel, 0, 100, ct))!.Coverage);
        using var feed = new DelayedFeed();
        feed.Resume.SetResult();
        var source = new NewsSource(feed, NewsFixture.Limits, cache);
        var status = await source.CollectAsync(selected, channel, 0, 100, ct);
        Assert.Equal("Подтверждённый интервал архива", status.Status);
        Assert.Equal(0, feed.Requests);
    }

    [Fact]
    public async Task RollbackNeverPublishesCorrectionsAndRestartRespectsHistoricalCutoff()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = new ResearchDb(OwnerConnection);
        await db.Database.ExecuteSqlRawAsync("""
            UPDATE news_channels SET automatic=false;
            UPDATE news_channels SET automatic=true,verification='verified',proof='test',checked_at=now() WHERE id='Fed'
            """, ct);
        var store = Stores();
        var budget = new CandleBudget();
        budget.Update(1000000, 50);
        var cache = new NewsCache(store.Archive, budget, Options(true), ct);
        var original = await store.News.SelectNewsAsync("ETHUSDT", ct);
        var fed = original.Channels.Single(x => x.Id == "Fed");
        NewsDay Batch(long at, string title, string? supersedes)
        {
            var item = new Publication("Fed", "https://www.federalreserve.gov/release", title, title, "Fed", at);
            var id = ResearchProtocol.Hash(JsonSerializer.Serialize(item, ResearchProtocol.Json));
            return new([new(id, item, at, at, "test")], [new(id, id, fed.Publisher, title, fed.Topic,
                "Сообщение", at, at, supersedes, supersedes != null)], []);
        }
        var initial = Batch(10, "release", null);
        await cache.RecordAsync(original, fed, initial, ct);
        var first = await store.News.SelectNewsAsync("ETHUSDT", ct);
        var channel = first.Channels.Single(x => x.Id == "Fed");
        var saved = await cache.RangeAsync(first, channel, 0, 30, ct);
        var correction = Batch(20, "withdrawal", initial.Facts.Single().Id);
        var invalid = correction with { Facts = [correction.Facts.Single() with { Evidence = "missing" }] };
        await Assert.ThrowsAsync<InvalidDataException>(() => cache.RecordAsync(first, channel, invalid, ct));
        Assert.Equal(JsonSerializer.Serialize(saved), JsonSerializer.Serialize(await cache.RangeAsync(first, channel, 0, 30, ct)));
        Assert.Single(await store.Contexts.Revisions(30, ct));
        // Обновление от другого писателя не сбрасывает локальные записи кэша.
        Assert.NotNull(await Stores().Archive.RecordDayAsync(channel.Revision, first.Generation, correction, ct));
        Assert.Null(await cache.RangeAsync(first, channel, 0, 30, ct));
        var latest = await store.News.SelectNewsAsync("ETHUSDT", ct);
        var updated = latest.Channels.Single(x => x.Id == "Fed");
        var historical = await cache.RangeAsync(latest, updated, 0, 20, ct);
        Assert.Equal(JsonSerializer.Serialize(saved), JsonSerializer.Serialize(historical));
        var current = await cache.RangeAsync(latest, updated, 0, 21, ct);
        Assert.Equal(2, current!.Versions.Length);
        Assert.True(current.Facts.Last().Withdrawn);
        var restarted = new NewsCache(Stores().Archive, new CandleBudget(), Options(false), ct);
        Assert.Equal(JsonSerializer.Serialize(current), JsonSerializer.Serialize(await restarted.RangeAsync(latest, updated, 0, 21, ct)));
    }

    private sealed class RegisterFeed : HttpMessageHandler, IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(this, false);
        internal int Requests;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            var message = new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent("""{"count":0,"total_pages":0,"results":[]}"""),
            };
            message.Headers.Date = DateTimeOffset.UtcNow.AddSeconds(-2);
            message.Headers.CacheControl = new() { Public = true, MaxAge = TimeSpan.FromMinutes(3) };
            return Task.FromResult(message);
        }
    }

    [Fact]
    public async Task FreshBoundedRegisterReusesOnlyItsIndexAndSharedFeedDownloadsOnce()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = new ResearchDb(OwnerConnection);
        await db.Database.ExecuteSqlRawAsync("""
            UPDATE news_channels SET automatic=false;
            UPDATE news_channels SET automatic=true,verification='verified',proof='test',checked_at=now() WHERE id='source-register'
            """, ct);
        var store = Stores();
        var cache = new NewsCache(store.Archive, new CandleBudget(), Options(false), ct);
        using var feed = new RegisterFeed();
        var source = new NewsSource(feed, NewsFixture.Limits, cache);
        async Task<string> Read(long end)
        {
            var selected = await store.News.SelectNewsAsync("ETHUSDT", ct);
            return Assert.Single(await source.AcquireAsync(selected, 1, end, ct)).Status;
        }
        Assert.Contains("Полный индекс", await Read(NewsDay.Width));
        Assert.Contains("Подтверждённый интервал", await Read(NewsDay.Width));
        Assert.Equal(1, feed.Requests);
        Assert.Contains("Полный индекс", await Read(2 * NewsDay.Width));
        Assert.Equal(2, feed.Requests);
        await db.Database.ExecuteSqlRawAsync("""
            UPDATE news_channels SET automatic=false;
            UPDATE news_channels SET automatic=true,verification='verified',proof='test',checked_at=now() WHERE id='Fed';
            INSERT INTO news_channels(id,publisher,format,url,topic,enabled,verification,automatic,proof,checked_at)
            SELECT 'second',publisher,format,url,'other',true,'verified',true,'test',now() FROM news_channels WHERE id='Fed'
            """, ct);
        using var rss = new DelayedFeed();
        rss.Resume.SetResult();
        var feeds = new NewsSource(rss, NewsFixture.Limits, cache);
        var selection = await store.News.SelectNewsAsync("ETHUSDT", ct);
        Assert.Equal(2, (await feeds.AcquireAsync(selection, 1, NewsDay.Width, ct)).Length);
        Assert.Equal(1, rss.Requests);
        Assert.Equal(1, feeds.PublisherRequests);
    }

    [Fact]
    public async Task LastChannelCancelsSharedDownloadAndReleasesTheFeed()
    {
        var ct = TestContext.Current.CancellationToken;
        var feed = new NewsSource.FeedRead();
        using var first = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var initial = feed.Once(async token =>
        {
            try { await Task.Delay(TimeSpan.FromSeconds(10), token); }
            finally { stopped.TrySetResult(); }
            return ("unused", 0L);
        }, first.Token);
        await first.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => initial);
        await stopped.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
        Assert.Equal(("retry", 20L), await feed.Once(_ => Task.FromResult(("retry", 20L)), ct));
    }

    [Fact]
    public async Task CancellingOneChannelDoesNotAbortAnIdenticalFeedForAnotherChannel()
    {
        var ct = TestContext.Current.CancellationToken;
        var feed = new NewsSource.FeedRead();
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        async Task<(string, long)> Download(CancellationToken token)
        {
            Interlocked.Increment(ref calls);
            await resume.Task.WaitAsync(token);
            return ("release", 10);
        }
        using var first = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var initial = feed.Once(Download, first.Token);
        var remaining = feed.Once(Download, ct);
        await first.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => initial);
        resume.SetResult();
        Assert.Equal(("release", 10L), await remaining);
        Assert.Equal(("release", 10L), await feed.Once(Download, ct));
        Assert.Equal(1, calls);
    }

    private sealed class DelayedFeed : HttpMessageHandler, IHttpClientFactory
    {
        internal readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Requests;

        public HttpClient CreateClient(string name) => new(this, false);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Interlocked.Increment(ref Requests);
            Started.TrySetResult();
            await Resume.Task.WaitAsync(token);
            return new(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent("<rss><channel><item><title>Release</title><link>https://www.federalreserve.gov/release</link></item></channel></rss>"),
            };
        }
    }

    [Fact]
    public async Task ConcurrentAcquisitionSurvivesCancellationOfTheFirstReader()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = new ResearchDb(OwnerConnection);
        await db.Database.ExecuteSqlRawAsync("""
            UPDATE news_channels SET automatic=false;
            UPDATE news_channels SET automatic=true,verification='verified',proof='test',checked_at=now() WHERE id='Fed'
            """, ct);
        var archive = Stores();
        var alice = await archive.News.SelectNewsAsync("ETHUSDT", ct);
        var bob = await archive.News.SelectNewsAsync("ATOMUSDT", ct);
        using var feed = new DelayedFeed();
        var cache = new NewsCache(archive.Archive, new CandleBudget(), NewsFixture.Limits, ct);
        var source = new NewsSource(feed, NewsFixture.Limits, cache);
        using var first = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var pending = source.AcquireAsync(alice, 0, 100, first.Token);
        await feed.Started.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
        var remaining = source.AcquireAsync(bob, 0, 100, ct);
        Assert.Equal(1, cache.Joined);
        await first.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        feed.Resume.SetResult();
        Assert.Equal("Fed", Assert.Single(await remaining).Source);
        Assert.Single(await archive.Contexts.Revisions(long.MaxValue, ct));
        Assert.Equal(1, feed.Requests);
        Assert.Equal(1, source.PublisherRequests);
    }

    private static NewsOptions Options(bool enabled) => new()
    {
        CacheEnabled = enabled, RequestSeconds = 10, OperationSeconds = 30, ResponseBytes = 8192, Parallelism = 3,
    };

    [Fact]
    public async Task ArchiveRemainsAuthoritativeAcrossOverlappingReadersAndRevocation()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = new ResearchDb(OwnerConnection);
        await db.Database.ExecuteSqlRawAsync("""
            UPDATE news_channels SET automatic=false;
            UPDATE news_channels SET automatic=true,verification='verified',proof='test',checked_at=now() WHERE id='Fed'
            """, ct);
        var archive = Stores();
        var original = await archive.News.SelectNewsAsync("ETHUSDT", ct);
        var fed = original.Channels.Single(x => x.Id == "Fed");
        var budget = new CandleBudget();
        budget.Update(1000000, 50);
        var cache = new NewsCache(archive.Archive, budget, Options(true), ct);
        var uncached = new NewsCache(archive.Archive, budget, Options(false), ct);
        var item = new Publication("Fed", "https://example.org/news", "release", "release", "Fed", 20);
        var id = ResearchProtocol.Hash(JsonSerializer.Serialize(item, ResearchProtocol.Json));
        var batch = new NewsDay([new(id, item, 25, 25, "test")],
            [new("id", id, "Fed", "release", "rates", "Анонс", 20, 25, null, false)],
            [new(10, NewsDay.Width + 5, 27, 50, false, "gap", 1, 1)]);
        Assert.NotNull(await cache.RecordAsync(original, fed, batch, ct));
        Assert.Null(await cache.ReadAsync(original, fed, 0, ct));

        var alice = await archive.News.SelectNewsAsync("ETHUSDT", ct);
        var bob = await archive.News.SelectNewsAsync("ATOMUSDT", ct);
        var channel = alice.Channels.Single(x => x.Id == "Fed");
        var first = await cache.ReadAsync(alice, channel, 0, ct);
        Assert.NotNull(first);
        Assert.Equal(id, Assert.Single(first.Versions).Id);
        Assert.Equal("Анонс", Assert.Single(first.Facts).Phase);
        Assert.False(Assert.Single(first.Coverage).Complete);
        var before = cache.BlockReads;
        var second = await cache.ReadAsync(bob, channel, 0, ct);
        Assert.Equal(before, cache.BlockReads);
        Assert.Same(first, second);
        var next = await cache.ReadAsync(bob, channel, NewsDay.Width, ct);
        Assert.NotNull(next);
        Assert.Empty(next.Versions);
        Assert.Single(next.Coverage);
        Assert.Equal(before + 1, cache.BlockReads);
        var cold = await uncached.ReadAsync(bob, channel, 0, ct);
        Assert.Equal(JsonSerializer.Serialize(first), JsonSerializer.Serialize(cold));
        Assert.Equal(1, uncached.BlockReads);
        budget.Update(0, 50);
        Assert.Equal(0, budget.Memory.Weight);
        Assert.Equal(JsonSerializer.Serialize(first), JsonSerializer.Serialize(await cache.ReadAsync(alice, channel, 0, ct)));
        await SupplyChannelAsync(db, "Fed", row => row["enabled"] = false, ct);
        Assert.Null(await cache.ReadAsync(bob, channel, 0, ct));
        Assert.DoesNotContain((await archive.News.SelectNewsAsync("ETHUSDT", ct)).Channels, x => x.Id == "Fed");
    }
}
