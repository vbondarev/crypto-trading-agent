using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Simulator.Application.Studies;
using Xunit;
using Simulator.Application.Storage.Database;
using Simulator.Application.Storage.Repositories;
using Simulator.Application.Storage.Seeding;

namespace Simulator.Postgres.Tests;

public sealed partial class MigrationTests
{
    [Fact]
    public async Task ReplayKeepsDeletedCoinReserved()
    {
        var token = TestContext.Current.CancellationToken;
        await using var db = new ResearchDb(OwnerConnection);
        await DirectoryInitializer.InitializeAsync(db, Fixture.Files(), NullLogger.Instance, token);
        await db.Database.ExecuteSqlRawAsync("DELETE FROM coins WHERE id=100", token);
        await DatabaseAccess.MigrateAsync(OwnerConnection, token);
        await DirectoryInitializer.InitializeAsync(db, Fixture.Files(), NullLogger.Instance, token);
        Assert.True(await db.Database.SqlQueryRaw<bool>("""
            SELECT NOT EXISTS(SELECT FROM coins WHERE id=100)
                AND EXISTS(SELECT FROM init_values WHERE table_name='coins' AND row_key='[100]')
                AND nextval(pg_get_serial_sequence('public.coins','id'))=101 AS "Value"
            """).SingleAsync(token));
    }

    [Fact]
    public async Task ProjectEvidenceAndRetractionRemainReadableAfterReplay()
    {
        var token = TestContext.Current.CancellationToken;
        await using var db = new ResearchDb(OwnerConnection);
        await DirectoryInitializer.InitializeAsync(db, Fixture.Files(), NullLogger.Instance, token);
        const string scope = "coin:2";
        var item = new Publication("project-4", "https://project.example.org/4", "Fixture", "", "legacy2", 100);
        var body = System.Text.Json.JsonSerializer.Serialize(item, ResearchStore.Json);
        var evidence = ResearchStore.Hash(body);
        await db.Database.ExecuteSqlAsync($"""
            UPDATE news_channels SET automatic=true, verification='verified' WHERE id='project-4';
            INSERT INTO publication_versions VALUES ({evidence},{body});
            INSERT INTO publication_observations VALUES ({evidence},100);
            INSERT INTO news_evidence SELECT revision,{evidence},100,100,100
                FROM news_channels WHERE id='project-4';
            INSERT INTO news_facts(revision,id,publication_id,phase_at,available,author,action,scope,phase,supersedes,withdrawn)
                SELECT revision,'project-evidence',{evidence},100,100,'legacy2','Fixture',{scope},'Сообщение',NULL,false
                FROM news_channels WHERE id='project-4';
            """, token);

        await DatabaseAccess.MigrateAsync(OwnerConnection, token);
        await DirectoryInitializer.InitializeAsync(db, Fixture.Files(), NullLogger.Instance, token);
        var store = new ResearchStore(Connection);
        var selection = await store.SelectNewsAsync("ETHUSDT", token);
        var channel = Assert.Single(selection.Channels, x => x.Id == "project-4");
        Assert.Equal("coin:2", channel.Asset);
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO news_facts(revision,id,publication_id,phase_at,available,author,action,scope,phase,supersedes,withdrawn)
                VALUES ({channel.Revision},'new-retraction',{evidence},100,101,'legacy2','Fixture','coin:2',
                    'Сообщение','project-evidence',true)
            """, token);

        var current = Assert.Single((await store.SelectNewsAsync("ETHUSDT", token)).Channels, x => x.Id == channel.Id);
        var day = await store.ReadDayAsync(current.Revision, current.Epoch, 0, _ => false, _ => Task.CompletedTask, token);
        Assert.NotNull(day);
        Assert.Equal(item, Assert.Single(day.Versions).Item);
        Assert.Collection(day.Facts,
            claim => Assert.Equal(scope, claim.Scope),
            claim =>
            {
                Assert.Equal("coin:2", claim.Scope);
                Assert.Equal("project-evidence", claim.Supersedes);
                Assert.True(claim.Withdrawn);
            });
    }
}
