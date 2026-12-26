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

    // Имитируем расхождение внутри той же транзакции без подмены или отключения триггеров.
    private sealed class DistortResult(string target) : DbCommandInterceptor
    {
        public override async ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData,
            int result, CancellationToken cancellationToken = default)
        {
            if (!command.CommandText.StartsWith("UPDATE public.news_publishers ", StringComparison.Ordinal))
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
    public async Task StableChannelIdViolationRollsBackArchiveAndGeneration()
    {
        await using var db = new ResearchDb(OwnerConnection);
        var before = await GenerationAsync(db);
        var fed = db.NewsChannels.Where(c => c.Id == "Fed");
        var revision = await fed.Select(c => c.Revision).SingleAsync(Token);
        var error = await Assert.ThrowsAsync<PostgresException>(() =>
            fed.ExecuteUpdateAsync(s => s.SetProperty(c => c.Id, "unused-id"), Token));
        Assert.Equal(PostgresErrorCodes.RaiseException, error.SqlState);
        Assert.Equal("Stable channel id required", error.MessageText);
        Assert.Equal(revision, await fed.Select(c => c.Revision).SingleAsync(Token));
        Assert.False(await db.NewsChannelHistory.AnyAsync(Token));
        Assert.Equal(before, await GenerationAsync(db));
    }

    [Fact]
    public async Task StatementTriggersCountEmptyUpdatesButCoinBindingsCountRows()
    {
        await using var db = new ResearchDb(OwnerConnection);
        db.NewsPublishers.Add(new() { Id = "unused", Name = "Unused", Category = "crypto", Purpose = "context" });
        await db.SaveChangesAsync(Token);
        var before = await GenerationAsync(db);
        Assert.Equal(0, await db.NewsPublishers.Where(p => p.Id == "absent")
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.Name, "x"), Token));
        Assert.Equal(before + 1, await GenerationAsync(db));
        Assert.Equal(1, await db.NewsPublishers.Where(p => p.Id == "unused")
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.Name, "Unused"), Token));
        Assert.Equal(before + 3, await GenerationAsync(db));
        await db.ProjectSources.ExecuteUpdateAsync(s => s.SetProperty(p => p.LastSuccess, 1L), Token);
        await db.Coins.ExecuteUpdateAsync(s => s.SetProperty(c => c.Name, c => c.Name), Token);
        await db.Coins.Where(c => c.Id < 0).ExecuteDeleteAsync(Token);
        Assert.Equal(before + 3, await GenerationAsync(db));
        await db.ProjectSources.ExecuteUpdateAsync(s => s.SetProperty(p => p.Proof, p => p.Proof), Token);
        Assert.Equal(before + 4, await GenerationAsync(db));
        await db.Coins.Where(c => c.Id <= 2).ExecuteUpdateAsync(s => s.SetProperty(c => c.InstrumentId, c => c.InstrumentId), Token);
        Assert.Equal(before + 6, await GenerationAsync(db));
    }

    [Fact]
    public async Task EqualPublisherValuesResetApprovalButEqualChannelIdentityOnlyRenewsRevision()
    {
        await using var db = new ResearchDb(OwnerConnection);
        var before = await GenerationAsync(db);
        var fed = db.NewsChannels.AsNoTracking().Where(c => c.Id == "Fed");
        var first = await fed.SingleAsync(Token);
        Assert.True(first.Automatic);
        await fed.ExecuteUpdateAsync(s => s.SetProperty(c => c.Url, c => c.Url), Token);
        var second = await fed.SingleAsync(Token);
        Assert.NotEqual(first.Revision, second.Revision);
        Assert.True(second.Automatic);
        Assert.Equal(first.Proof, second.Proof);
        await db.NewsPublishers.Where(p => p.Id == "195").ExecuteUpdateAsync(s => s.SetProperty(p => p.Name, p => p.Name), Token);
        var third = await fed.SingleAsync(Token);
        Assert.NotEqual(second.Revision, third.Revision);
        Assert.False(third.Automatic);
        Assert.Equal("pending", third.Verification);
        Assert.Equal(before + 3, await GenerationAsync(db));
        var history = await db.NewsChannelHistory.Where(c => c.Id == "Fed").Select(c => c.Revision).ToArrayAsync(Token);
        Assert.Equal(new[] { first.Revision, second.Revision }.Order(), history.Order());
    }

    [Fact]
    public async Task BatchSizeDoesNotMultiplyCommandsOrGenerationAndRollbackRestoresHistory()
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
            await using (var transaction = await db.Database.BeginTransactionAsync(Token))
            {
                commands.Clear();
                Assert.Equal(size, await selected.ExecuteUpdateAsync(s => s.SetProperty(c => c.Topic, "changed"), Token));
                Assert.Single(commands);
                Assert.Equal(before + 2, await GenerationAsync(db));
                var changed = await selected.ToArrayAsync(Token);
                Assert.All(changed, c =>
                {
                    Assert.DoesNotContain(c.Revision, original);
                    Assert.Equal("pending", c.Verification);
                    Assert.False(c.Automatic);
                    Assert.Null(c.Proof);
                    Assert.Null(c.CheckedAt);
                    Assert.Equal("Требуется повторная проверка", c.Limitations);
                });
                commands.Clear();
                Assert.Equal(size, await selected.ExecuteDeleteAsync(Token));
                Assert.Single(commands);
                Assert.Equal(before + 3, await GenerationAsync(db));
                var archived = await history.Select(h => h.Revision).ToArrayAsync(Token);
                Assert.Equal(original.Concat(changed.Select(c => c.Revision)).Order(), archived.Order());
                await transaction.RollbackAsync(Token);
            }
            Assert.Equal(before + 1, await GenerationAsync(db));
            Assert.False(await history.AnyAsync(Token));
            Assert.Equal(original.Order(), (await selected.Select(c => c.Revision).ToArrayAsync(Token)).Order());
        }
    }

    [Fact]
    public async Task RestrictedRoleCannotWriteDirectoryHistoryOrEpochs()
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
            db.NewsEpochs.ExecuteUpdateAsync(s => s.SetProperty(e => e.Generation, 1L), Token));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, denied.SqlState);
        db.NewsEpochs.Add(new() { Revision = Guid.NewGuid(), Generation = 1 });
        var insert = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(Token));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, Assert.IsType<PostgresException>(insert.InnerException).SqlState);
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
        await db.NewsChannels.Where(c => c.Id == "Fed").ExecuteUpdateAsync(s => s.SetProperty(c => c.Enabled, false), Token);
        Assert.Null(await store.Archive.RecordDayAsync(channel.Revision, selection.Generation, data, Token));
    }
}
