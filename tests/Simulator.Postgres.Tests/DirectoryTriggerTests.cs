using System.Data.Common;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Simulator.Application.Storage.News;
using Simulator.Application.Studies;
using Simulator.Contracts.Studies;
using Simulator.Persistence.Database;
using Simulator.Persistence.Seeding;
using Xunit;

namespace Simulator.Postgres.Tests;

public sealed class DirectoryTriggerTests : TestDatabase
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static Task<long> GenerationAsync(ResearchDb db) =>
        db.NewsDirectory.Select(d => d.Generation).SingleAsync(Token);

    // Имитируем расхождение внутри той же транзакции без изменения схемы.
    private sealed class DistortResult(string target) : DbCommandInterceptor
    {
        public override async ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData,
            int result, CancellationToken cancellationToken = default)
        {
            if (!command.CommandText.StartsWith("UPDATE news_channels AS ", StringComparison.Ordinal))
            {
                return result;
            }

            await using var db = new ResearchDb();
            db.Database.SetDbConnection(command.Connection!);
            await using var enlisted = await db.Database.UseTransactionAsync(command.Transaction!, cancellationToken);
            switch (target)
            {
                case "archive":
                    await db.NewsChannelHistory.Where(h => h.Id == "Fed").ExecuteDeleteAsync(cancellationToken);
                    break;
                case "state":
                    await db.NewsChannels.Where(c => c.Id == "Fed")
                        .ExecuteUpdateAsync(s => s.SetProperty(c => c.Enabled, false), cancellationToken);
                    break;
                case "generation":
                    await db.NewsDirectory.ExecuteUpdateAsync(s => s.SetProperty(d => d.Generation, d => d.Generation + 1), cancellationToken);
                    break;
            }
            return result;
        }
    }

    [Theory]
    [InlineData("archive", "Unexpected channel archive or revision")]
    [InlineData("state", "Unexpected channel state after seed")]
    [InlineData("generation", "Unexpected directory generation after seed")]
    public async Task PredictionMismatchRollsBackTheEntireSeed(string target, string reason)
    {
        var options = new DbContextOptionsBuilder<ResearchDb>().UseNpgsql(OwnerConnection)
            .AddInterceptors(new DistortResult(target)).Options;
        await using var db = new ResearchDb(options);
        var path = Fixture.Files()["news_publishers"];
        var text = await File.ReadAllTextAsync(path, Token);
        await File.WriteAllTextAsync(path, text.Replace("Synthetic Fed", "Revised Fed"), Token);
        var files = new Dictionary<string, string> { ["news_publishers"] = path };
        var before = await GenerationAsync(db);
        var channels = await db.NewsChannels.OrderBy(c => c.Id).Select(c => c.Revision).ToArrayAsync(Token);
        var baseline = db.InitValues.OrderBy(v => v.TableName).ThenBy(v => v.RowKey).Select(v => v.Payload);
        var values = await baseline.ToArrayAsync(Token);
        var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
            DirectoryInitializer.InitializeAsync(db, files, NullLogger.Instance, Token));
        Assert.Equal(reason, error.Message);
        Assert.Equal(before, await GenerationAsync(db));
        Assert.True(await db.NewsPublishers.AnyAsync(p => p.Id == "195" && p.Name == "Synthetic Fed", Token));
        Assert.Equal(channels, await db.NewsChannels.OrderBy(c => c.Id).Select(c => c.Revision).ToArrayAsync(Token));
        Assert.False(await db.NewsChannelHistory.AnyAsync(Token));
        Assert.Equal(values, await baseline.ToArrayAsync(Token));
    }

    [Fact]
    public async Task SeedPublisherUpdateArchivesAndResetsEveryChannelOutsideTheFileOnce()
    {
        await using var db = new ResearchDb(OwnerConnection);
        var path = Fixture.Files()["news_publishers"];
        var text = await File.ReadAllTextAsync(path, Token);
        await File.WriteAllTextAsync(path, text.Replace("Synthetic Fed", "Revised Fed"), Token);
        var files = new Dictionary<string, string> { ["news_publishers"] = path };
        var channels = await db.NewsChannels.AsNoTracking().ToDictionaryAsync(c => c.Id, Token);
        var before = await GenerationAsync(db);
        var directory = SeedTable.Ordered.Single(t => t.Name == "news_publishers");
        var input = await directory.ReadAsync(path, Token);
        var publisher = SeedJson.Incoming(directory.Name, input.EnumerateArray().Single(p => p.GetProperty("id").GetString() == "195"));
        var key = SeedJson.Key(directory, publisher);
        var priorValues = await SeedReader.PreviousAsync(db, directory.Name, [key], Token);
        var actual = await SeedReader.CurrentAsync(db, directory, [publisher], Token);
        var change = Assert.IsType<SeedChange>(SeedRules.Decide(directory, publisher, actual[key], priorValues[key], false));
        Assert.Equal(["name"], change.Fields);
        Assert.True(SeedRules.ResetsPublisher(change.Fields));
        var affected = channels.Values.Where(c => c.Publisher == "195").Select(c => c.Id).Order().ToArray();
        var keys = affected.Select(id => JsonSerializer.Serialize(new[] { id })).ToArray();
        var baselines = await SeedReader.PreviousAsync(db, "news_channels", keys, Token);
        var expected = baselines.ToDictionary(p => p.Key, p => PredictPublisherReset(p.Value));

        var applied = await DirectoryInitializer.InitializeAsync(db, files, NullLogger.Instance, Token);
        Assert.Equal(1, applied["news_publishers"].Updated);
        var repeat = await DirectoryInitializer.InitializeAsync(db, files, NullLogger.Instance, Token);
        Assert.Equal(0, repeat["news_publishers"].Updated);

        // Одна команда издателя и одна каскадная команда для двух его каналов.
        Assert.Equal(before + 2, await GenerationAsync(db));
        var archived = await db.NewsChannelHistory.ToDictionaryAsync(h => h.Id, Token);
        Assert.Equal(["Fed", "FedAll"], affected);
        Assert.Equal(affected, archived.Keys.Order());
        var saved = await SeedReader.PreviousAsync(db, "news_channels", keys, Token);
        Assert.Equal(2, expected.Count);
        foreach (var (rowKey, payload) in expected)
        {
            Assert.True(JsonNode.DeepEquals(payload, saved[rowKey]));
        }
        var current = await db.NewsChannels.AsNoTracking().ToDictionaryAsync(c => c.Id, Token);
        Assert.Equal(channels.Count, current.Count);
        foreach (var (id, prior) in channels)
        {
            var next = current[id];
            if (prior.Publisher != "195")
            {
                Assert.Equal(prior.Revision, next.Revision);
                continue;
            }

            var old = archived[id];
            Assert.Equal(prior.Revision, old.Revision);
            Assert.Equal(prior.Proof, old.Proof);
            Assert.Equal(prior.CheckedAt, old.CheckedAt);
            Assert.Equal(prior.Verification, old.Verification);
            Assert.Equal(prior.Automatic, old.Automatic);
            Assert.NotEqual(old.Revision, next.Revision);
            Assert.Equal(prior.Enabled, next.Enabled);
            Assert.Equal(prior.Limitations, next.Limitations);
            Assert.Equal("pending", next.Verification);
            Assert.False(next.Automatic);
            Assert.Null(next.Proof);
            Assert.Null(next.CheckedAt);
        }
    }

    // Независимый прогноз для первой смены издателя без файла каналов.
    private static JsonObject PredictPublisherReset(JsonObject baseline)
    {
        var result = baseline.DeepClone().AsObject();
        result["_recheckAfter"] = baseline["checked_at"]?.DeepClone();
        result["verification"] = "pending";
        result["automatic"] = false;
        result["checked_at"] = null;
        result["proof"] = null;
        return result;
    }

    [Fact]
    public async Task SeedCannotSetRevisionOrDuplicateChannelIdentity()
    {
        await using var db = new ResearchDb(OwnerConnection);
        var before = await GenerationAsync(db);
        var fed = db.NewsChannels.Where(c => c.Id == "Fed");
        var revision = await fed.Select(c => c.Revision).SingleAsync(Token);
        var file = Fixture.Files()["news_channels"];
        var original = await File.ReadAllTextAsync(file, Token);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            SupplyChannelAsync(db, "Fed", row => row["revision"] = Guid.NewGuid(), Token));
        await File.WriteAllTextAsync(file, original, Token);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            SupplyChannelAsync(db, "Fed", row => row["id"] = "FedAll", Token));
        Assert.Equal(revision, await fed.Select(c => c.Revision).SingleAsync(Token));
        Assert.False(await db.NewsChannelHistory.AnyAsync(Token));
        Assert.Equal(before, await GenerationAsync(db));
    }

    [Fact]
    public async Task GenerationCountsCoinBindingsButNotNamesOrLastSuccess()
    {
        await using var db = new ResearchDb(OwnerConnection);
        var before = await GenerationAsync(db);
        await using var app = new ResearchDb(Connection);
        await app.ProjectSources.ExecuteUpdateAsync(s => s.SetProperty(p => p.LastSuccess, 1L), Token);
        await SupplyAsync(db, "coins", rows => rows[3]!["name"] = "new", Token);
        Assert.Equal(before, await GenerationAsync(db));
        await SupplyAsync(db, "instruments", rows =>
        {
            rows.Add(JsonSerializer.SerializeToNode(SyntheticDirectory.Instrument("TEST4USDT")));
            rows.Add(JsonSerializer.SerializeToNode(SyntheticDirectory.Instrument("TEST5USDT")));
        }, Token);
        await SupplyAsync(db, "coins", rows =>
        {
            rows[3]!["instrument"] = JsonSerializer.SerializeToNode(SyntheticDirectory.Instrument("TEST4USDT"));
            rows[4]!["instrument"] = JsonSerializer.SerializeToNode(SyntheticDirectory.Instrument("TEST5USDT"));
        }, Token);
        Assert.Equal(before + 2, await GenerationAsync(db));
        await SupplyAsync(db, "project_sources", rows =>
        {
            rows[0]!["proof"] = "first";
            rows[1]!["proof"] = "second";
        }, Token);
        Assert.Equal(before + 3, await GenerationAsync(db));
    }

    [Fact]
    public async Task EmptyPublisherCascadeCountsOncePerPublisherAndRepeatIsIdle()
    {
        await using var db = new ResearchDb(OwnerConnection);
        var before = await GenerationAsync(db);
        await SupplyAsync(db, "news_publishers", rows =>
        {
            foreach (var id in new[] { "empty-a", "empty-b" })
            {
                rows.Add(JsonSerializer.SerializeToNode(new
                {
                    id, name = id, category = "crypto", purpose = "context", competence = "", reserve = false, selected = false,
                }));
            }
        }, Token);
        Assert.Equal(before + 1, await GenerationAsync(db));
        await SupplyAsync(db, "news_publishers", rows =>
        {
            rows[^1]!["name"] = "New B";
            rows[^2]!["name"] = "New A";
        }, Token);
        Assert.Equal(before + 4, await GenerationAsync(db));
        await SupplyAsync(db, "news_publishers", _ => { }, Token);
        Assert.Equal(before + 4, await GenerationAsync(db));
        Assert.False(await db.NewsChannelHistory.AnyAsync(Token));
    }

    [Fact]
    public async Task PublisherThenChannelInOneSeedArchivesBothRevisions()
    {
        await using var db = new ResearchDb(OwnerConnection);
        var files = Fixture.Files();
        var before = await GenerationAsync(db);
        var fed = db.NewsChannels.AsNoTracking().Where(c => c.Id == "Fed");
        var first = await fed.SingleAsync(Token);
        var text = await File.ReadAllTextAsync(files["news_publishers"], Token);
        await File.WriteAllTextAsync(files["news_publishers"], text.Replace("Synthetic Fed", "Revised Fed"), Token);
        var input = JsonNode.Parse(await File.ReadAllTextAsync(files["news_channels"], Token))!;
        var source = input["rows"]!.AsArray().Single(r => r!["id"]!.GetValue<string>() == "Fed")!;
        source["topic"] = "new topic";
        source["checked_at"] = "2024-02-01T00:00:00Z";
        await File.WriteAllTextAsync(files["news_channels"], input.ToJsonString(), Token);
        await DirectoryInitializer.InitializeAsync(db, files, NullLogger.Instance, Token);
        var latest = await fed.SingleAsync(Token);
        Assert.Equal(before + 3, await GenerationAsync(db));
        Assert.Equal("pending", latest.Verification);
        Assert.False(latest.Automatic);
        Assert.Equal("new topic", latest.Topic);
        var versions = await db.NewsChannelHistory.Where(c => c.Id == "Fed").ToArrayAsync(Token);
        Assert.Equal(2, versions.Length);
        Assert.Contains(versions, c => c.Revision == first.Revision && c.Automatic);
        Assert.Contains(versions, c => c.Revision != first.Revision && !c.Automatic && c.Topic == first.Topic);
        Assert.DoesNotContain(versions, c => c.Revision == latest.Revision);
        await DirectoryInitializer.InitializeAsync(db, files, NullLogger.Instance, Token);
        Assert.Equal(before + 3, await GenerationAsync(db));
        await SupplyChannelAsync(db, "Fed", row => row["checked_at"] = "2024-02-02T00:00:00Z", Token);
        Assert.True((await fed.SingleAsync(Token)).Automatic);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BatchSizeDoesNotMultiplyCommandsOrGenerationAndEveryRevisionIsArchived(bool proofOnly)
    {
        var commands = new List<string>();
        var options = new DbContextOptionsBuilder<ResearchDb>().UseNpgsql(OwnerConnection)
            .LogTo((id, _) => id == RelationalEventId.CommandExecuted, data =>
            {
                if (data is CommandExecutedEventData command)
                {
                    Assert.True(command.IsAsync);
                    commands.Add(command.Command.CommandText);
                }
            }).Options;
        await using var db = new ResearchDb(options);
        var path = Fixture.Files()["news_channels"];
        var files = new Dictionary<string, string> { ["news_channels"] = path };
        int? count = null;
        int? updateCount = null;
        foreach (var size in new[] { 1, 50 })
        {
            var rows = Enumerable.Range(1, size).Select(i => new
            {
                id = $"batch-{size}-{i}", publisher = "127", format = "rss", topic = "test",
                url = $"https://example.org/{size}/{i}", enabled = true, parameters = new { },
                verification = "verified", automatic = true, proof = "original", checked_at = "2024-01-01T00:00:00Z",
                limitations = "test",
            }).ToArray();
            var ids = rows.Select(r => r.id).ToArray();
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(new { version = 1, rows }), Token);
            var before = await GenerationAsync(db);
            commands.Clear();
            var result = await DirectoryInitializer.InitializeAsync(db, files, NullLogger.Instance, Token);
            Assert.Equal(size, result["news_channels"].Inserted);
            count ??= commands.Count;
            Assert.Equal(count.Value, commands.Count);
            var selected = db.NewsChannels.AsNoTracking().Where(c => ids.Contains(c.Id));
            var original = await selected.Select(c => c.Revision).ToArrayAsync(Token);
            Assert.Equal(size, original.Length);
            Assert.Equal(before + 1, await GenerationAsync(db));
            var history = db.NewsChannelHistory.Where(h => ids.Contains(h.Id));
            var update = rows.Select(r => proofOnly
                ? r with { proof = "changed-" + r.id }
                : r with { topic = "changed-" + r.id }).ToArray();
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(new { version = 1, rows = update }), Token);
            commands.Clear();
            var changed = await DirectoryInitializer.InitializeAsync(db, files, NullLogger.Instance, Token);
            Assert.Equal(size, changed["news_channels"].Updated);
            updateCount ??= commands.Count;
            Assert.Equal(updateCount.Value, commands.Count);
            Assert.Equal(before + 2, await GenerationAsync(db));
            var current = await selected.ToArrayAsync(Token);
            Assert.Equal(size, current.Length);
            Assert.All(current, c =>
            {
                Assert.DoesNotContain(c.Revision, original);
                if (proofOnly)
                {
                    Assert.Equal("test", c.Topic);
                    Assert.Equal("changed-" + c.Id, c.Proof);
                    Assert.Equal("verified", c.Verification);
                    Assert.True(c.Automatic);
                    return;
                }
                Assert.Equal("changed-" + c.Id, c.Topic);
                Assert.Equal("pending", c.Verification);
                Assert.False(c.Automatic);
                Assert.Null(c.Proof);
                Assert.Null(c.CheckedAt);
                Assert.Equal("Требуется повторная проверка", c.Limitations);
            });
            var archived = await history.Select(h => h.Revision).ToArrayAsync(Token);
            Assert.Equal(original.Order(), archived.Order());
        }
    }

    [Fact]
    public async Task RestrictedRoleCannotEditDirectoryHistoryOrDeleteEpochs()
    {
        await using var db = new ResearchDb(Connection);
        var denied = await Assert.ThrowsAsync<PostgresException>(() =>
            db.NewsPublishers.ExecuteUpdateAsync(s => s.SetProperty(p => p.Selected, false), Token));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, denied.SqlState);
        denied = await Assert.ThrowsAsync<PostgresException>(() => db.NewsChannelHistory.ExecuteDeleteAsync(Token));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, denied.SqlState);
        denied = await Assert.ThrowsAsync<PostgresException>(() => db.NewsEpochs.ExecuteDeleteAsync(Token));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, denied.SqlState);
        denied = await Assert.ThrowsAsync<PostgresException>(() =>
            db.NewsEpochs.ExecuteUpdateAsync(s => s.SetProperty(e => e.Revision, Guid.NewGuid()), Token));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, denied.SqlState);
        denied = await Assert.ThrowsAsync<PostgresException>(() =>
            db.Database.ExecuteSqlRawAsync("TRUNCATE news_epochs", Token));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, denied.SqlState);
    }

    [Fact]
    public async Task ConcurrentIntervalsAdvanceEpochAndRolledBackInsertIsInvisible()
    {
        var selection = await Stores().News.SelectNewsAsync("ETHUSDT", Token);
        var revision = selection.Channels.Single(c => c.Id == "Fed").Revision;
        var writers = new[] { Stores(), Stores() };
        var versions = await Task.WhenAll(writers.Select((writer, i) =>
            writer.Archive.RecordDayAsync(revision, selection.Generation,
                new NewsDay([], [], [new(0, 10, 20 + i, 30, false, "gap", 1, 0)]), Token)));
        Assert.Equal(new long?[] { 1, 2 }, versions.Order());

        await using var db = new ResearchDb(Connection);
        await using (var tx = await db.Database.BeginTransactionAsync(Token))
        {
            db.NewsIntervals.Add(new() { Revision = revision, ToMs = 10, Observed = 22, Expires = 30, Reason = "gap", ReasonBytes = 3 });
            await db.SaveChangesAsync(Token);
            Assert.Equal(2, await db.NewsEpochs.Select(e => e.Generation).SingleAsync(Token));
            await tx.RollbackAsync(Token);
        }
        Assert.Equal(2, await db.NewsEpochs.Select(e => e.Generation).SingleAsync(Token));
        Assert.Equal(2, await db.NewsIntervals.CountAsync(Token));
    }

    [Fact]
    public async Task OnlySuccessfulNewsInsertsAdvanceRevisionEpoch()
    {
        var store = Stores();
        var selection = await store.News.SelectNewsAsync("ETHUSDT", Token);
        var channel = selection.Channels.Single(c => c.Id == "Fed");
        var item = new Publication("Fed", "https://www.federalreserve.gov/news", "Release", "Release", "Fed", 20);
        var id = ResearchProtocol.Hash(JsonSerializer.Serialize(item, ResearchProtocol.Json));
        var data = new NewsDay([new(id, item, 100, 100, "test")],
            [new(id, id, channel.Publisher, item.Title, channel.Topic, "event", 20, 100, null, false)],
            [new(0, 10, 20, 30, false, "gap", 1, 0)]);
        Assert.Equal(3L, await store.Archive.RecordDayAsync(channel.Revision, selection.Generation, data, Token));
        Assert.Equal(3L, await store.Archive.RecordDayAsync(channel.Revision, selection.Generation, data, Token));
        await using var db = new ResearchDb(OwnerConnection);
        var epoch = await db.NewsEpochs.SingleAsync(Token);
        Assert.Equal(channel.Revision, epoch.Revision);
        Assert.Equal(3, epoch.Generation);
        await SupplyChannelAsync(db, "Fed", row => row["enabled"] = false, Token);
        Assert.Null(await store.Archive.RecordDayAsync(channel.Revision, selection.Generation, data, Token));
    }
}
