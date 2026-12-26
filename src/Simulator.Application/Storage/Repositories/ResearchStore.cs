using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using Simulator.Application.Storage.Database;
using Simulator.Application.Storage.Entities;

namespace Simulator.Application.Storage.Repositories;

using Research = Simulator.Contracts.Studies.Research;

internal sealed partial class ResearchStore(string connection) : IResearchStore, IResearchFeed
{
    internal static readonly JsonSerializerOptions Json = ResearchProtocol.Json;

    internal ResearchDb Open() => new(connection);

    public static string Hash(string value) => ResearchProtocol.Hash(value);

    internal static string ScopedKey(string owner, string key) => "profile:" + Hash(owner + ":" + key);

    private static Research Decode(string json) => JsonSerializer.Deserialize<Research>(json, Json)!;

    private static IQueryable<RunRow> Runs(ResearchDb db, string? owner = null) =>
        db.Set<RunRow>().Where(r => owner == null ||
            db.Set<AccountRow>().Any(a => a.Id == r.AccountId && a.CodexOwnerKey == owner));

    private static IQueryable<string> States(ResearchDb db, IQueryable<RunRow> runs) =>
        runs.OrderByDescending(r => r.RunNo).Select(r =>
            db.Set<ChangeRow>().Where(c => c.Version == r.Version && c.RunId == r.Id).Select(c => c.State).Single());

    private static async Task<Research?> First(ResearchDb db, IQueryable<RunRow> runs, CancellationToken token) =>
        await States(db, runs).FirstOrDefaultAsync(token) is string state ? Decode(state) : null;

    public async Task<Research?> FindRequest(string key, CancellationToken token = default)
    {
        await using var db = Open();
        return await First(db, Runs(db).Where(r => r.RequestKey == key), token);
    }

    public async Task<(int Status, Research? Run)> Create(string key, JsonElement body, Conditions? conditions, Func<CancellationToken, Task<string>> archive,
        string? trace = null, string? owner = null, Guid profile = default, CancellationToken token = default)
    {
        var hash = Hash(body.GetRawText());
        var identity = owner ?? string.Empty;
        if (owner != null)
        {
            key = ScopedKey(owner, key);
        }

        await using var db = Open();
        var runs = Runs(db, identity);
        var previous = runs.Where(r => r.RequestKey == key);
        // Не держим блокировку журнала во время чтения и закрепления комплекта инструкций.
        var instructions = conditions != null && !await previous.AnyAsync(token)
            ? await archive(token) : null;
        await using var tx = await db.Database.BeginTransactionAsync(token);
        await db.LockJournal(ResearchDb.ResearchJournalLock, token);
        if (await previous.Select(r => r.Fingerprint).SingleOrDefaultAsync(token) is string fingerprint)
        {
            return fingerprint == hash ? (202, await First(db, previous, token)) : (409, null);
        }

        if (conditions == null || instructions == null)
        {
            return (422, null);
        }

        if (await runs.AnyAsync(r => r.Active, token))
        {
            return (409, null);
        }

        var instrument = await InstrumentStore.GetOrCreateAsync(db, conditions.Symbol, token);
        var account = await db.Set<AccountRow>().SingleOrDefaultAsync(x => x.CodexOwnerKey == identity, token);
        if (account == null)
        {
            account = new() { CodexOwnerKey = identity, CreatedAt = DateTime.UtcNow };
            db.Add(account);
            await db.SaveChangesAsync(token);
        }

        var id = Guid.NewGuid();
        var run = new Research(id.ToString("N"), conditions, instructions, 0) { OriginalTraceId = trace };
        var row = new RunRow
        {
            Id = id, AccountId = account.Id, InstrumentId = instrument.Id, ProfileId = profile,
            RequestKey = key, Fingerprint = hash, CreatedAt = DateTime.UtcNow,
        };
        db.Add(row);
        db.Add(new ParametersRow
        {
            RunId = id, Side = conditions.Side, StartAt = conditions.Start.UtcDateTime, EndAt = conditions.End.UtcDateTime,
            Deposit = conditions.Deposit, Capital = conditions.Capital, Leverage = conditions.Leverage,
            Reinvest = conditions.Reinvest, Gain = conditions.Gain, Loss = conditions.Loss, Sensitivity = conditions.Sensitivity,
        });
        var saved = await Save(db, row, run, token);
        await tx.CommitAsync(token);
        return (202, saved);
    }

    public async Task<(string Owner, Guid Profile)?> Access(string id, CancellationToken token = default)
    {
        if (!Guid.TryParseExact(id, "N", out var key))
        {
            return null;
        }

        await using var db = Open();
        var access = await (from run in db.Set<RunRow>()
                      join account in db.Set<AccountRow>() on run.AccountId equals account.Id
                      where run.Id == key && account.CodexOwnerKey != string.Empty
                      select new { account.CodexOwnerKey, run.ProfileId }).SingleOrDefaultAsync(token);
        return access == null ? null : (access.CodexOwnerKey, access.ProfileId);
    }

    public async Task<Research?> Latest(string owner, CancellationToken token = default)
    {
        await using var db = Open();
        return await First(db, Runs(db, owner), token);
    }

    public async Task<Research?> Read(string? id = null, CancellationToken token = default)
    {
        await using var db = Open();
        if (id == null)
        {
            return await First(db, Runs(db), token);
        }

        return Guid.TryParseExact(id, "N", out var key) ? await First(db, Runs(db).Where(r => r.Id == key), token) : null;
    }

    public async Task<List<Research>> Archive(string owner, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        await using var db = Open();
        return (await States(db, Runs(db, owner).Where(r => !r.Active && !r.IsProbe &&
            (r.Status == "Completed" || r.Status == "Error" || r.Status == "MarketReady"))).ToListAsync(token)).Select(Decode).ToList();
    }

    public async Task<List<Research>> ActiveRuns(CancellationToken token = default)
    {
        await using var db = Open();
        return (await States(db, Runs(db).Where(r => r.Active)).ToListAsync(token)).Select(Decode).ToList();
    }

    public async Task<List<Research>> Changes(long after, string owner, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        await using var db = Open();
        var runs = Runs(db, owner);
        return (await db.Set<ChangeRow>().Where(c => c.Version > after && runs.Any(r => r.Id == c.RunId))
            .OrderBy(c => c.Version).Take(100).Select(c => c.State).ToListAsync(token)).Select(Decode).ToList();
    }

    public async Task<long> LatestVersion(CancellationToken token = default)
    {
        await using var db = Open();
        return await Last(db, token);
    }

    private static async Task<long> Last(ResearchDb db, CancellationToken token) =>
        await db.Set<ChangeRow>().MaxAsync(c => (long?)c.Version, token) ?? 0;

    public async Task<Research?> Change(Research expected, Research next, CancellationToken token = default)
    {
        await using var db = Open();
        await using var tx = await db.Database.BeginTransactionAsync(token);
        await db.LockJournal(ResearchDb.ResearchJournalLock, token);
        var id = Guid.Parse(expected.Id);
        var row = await db.Set<RunRow>().SingleOrDefaultAsync(r => r.Id == id && r.Active && r.Version == expected.Version, token);
        if (row == null || expected.Id != next.Id || expected.Conditions != next.Conditions)
        {
            return null;
        }

        var saved = await Save(db, row, next, token);
        await tx.CommitAsync(token);
        return saved;
    }

    private static async Task<Research> Save(ResearchDb db, RunRow row, Research run, CancellationToken token)
    {
        var saved = run with { Version = checked(await Last(db, token) + 1) };
        row.Version = saved.Version;
        row.OriginalTraceId = run.OriginalTraceId;
        row.Status = run.State.ToString();
        row.Active = run.Active;
        row.IsProbe = run.Probe;
        row.Cancelling = run.Cancelling;
        row.DataVersion = run.DataVersion;
        row.BaseRevision = long.TryParse(run.DataVersion?.Split('-')[0], out var revision) ? revision : null;
        row.InstructionVersion = run.InstructionVersion;
        row.MethodologyVersion = run.MethodologyVersion;
        row.ApiVersion = run.ApiVersion;
        row.Preparation = run.Preparation == null ? null : JsonSerializer.Serialize(run.Preparation, Json);
        row.CoordinatorSessionId = run.Session;
        row.Generation = run.Generation;
        row.SequenceNo = run.Sequence;
        row.ContextRead = run.ContextRead;
        row.Stage = run.Stage;
        row.Done = run.Done;
        row.Total = run.Total;
        row.CurrentAction = run.Action;
        row.Reason = run.Reason;
        row.Warning = run.Warning;
        row.RetryAt = run.RetryAt?.UtcDateTime;
        row.MarketCursor = run.MarketCursor == null ? null : JsonSerializer.Serialize(run.MarketCursor, Json);
        row.MarketDigest = run.MarketDigest;
        row.Results = JsonSerializer.Serialize(run.Results, Json);
        row.FinishedAt = run.Finished?.UtcDateTime;
        db.Add(new ChangeRow
        {
            Version = saved.Version, RunId = row.Id, RecordedAt = DateTime.UtcNow, State = JsonSerializer.Serialize(saved, Json),
        });
        await db.SaveChangesAsync(token);
        return saved;
    }
}
