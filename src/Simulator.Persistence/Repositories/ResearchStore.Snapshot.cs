using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using Simulator.Application.Studies;
using Simulator.Persistence.Database;
using Simulator.Persistence.Entities;

namespace Simulator.Persistence.Repositories;

using Research = Simulator.Contracts.Studies.Research;

internal sealed partial class ResearchStore
{
    public async Task<string?> Snapshot(string id, string owner, CancellationToken token = default)
    {
        if (!Guid.TryParseExact(id, "N", out var key))
        {
            return null;
        }

        var state = await First(db, Runs(db, owner).Where(r => r.Id == key), token);
        if (state == null || state.SearchState == null && (state.Active || state.State != ResearchStatus.MarketReady))
        {
            return null;
        }
        return await (from result in db.MarketResults
                join run in Runs(db, owner) on result.RunId equals run.Id
                where run.Id == key && run.Version == state.Version && run.MarketDigest == result.CalculationDigest
                select result.Snapshot).SingleOrDefaultAsync(token);
    }

    public async Task<string?> Calculation(string id, CancellationToken token = default)
    {
        return (await db.MarketResults.AsNoTracking().SingleOrDefaultAsync(x => x.RunId == Guid.Parse(id), token))?.Calculation;
    }

    public async Task<string?> SaveCalculationAsync(Research expected, string json, CancellationToken token = default)
    {
        if (expected is not { Active: true, Cancelling: false, ContextRead: true, Sequence: 1 or 2, Session: not null, DataVersion: not null })
        {
            return null;
        }

        using var write = db.BeginWrite();
        await using var tx = await db.Database.BeginTransactionAsync(token);
        await db.LockJournal(ResearchDb.ResearchJournalLock, token);
        var key = Guid.Parse(expected.Id);
        if (!await db.ResearchRuns.AnyAsync(r => r.Id == key && r.Active && !r.Cancelling && r.ContextRead &&
            r.Generation == expected.Generation && r.CoordinatorSessionId == expected.Session &&
            r.SequenceNo == expected.Sequence && r.DataVersion == expected.DataVersion &&
            r.ApiVersion == expected.ApiVersion && r.InstructionVersion == expected.InstructionVersion &&
            r.MethodologyVersion == expected.MethodologyVersion, token))
        {
            return null;
        }

        var result = await db.MarketResults.FindAsync([key], token);
        if (result == null)
        {
            result = new ResultRow
            {
                RunId = key, CalculationDigest = Hash(json), Calculation = json, CalculatedAt = DateTime.UtcNow,
            };
            db.Add(result);
            await db.SaveChangesAsync(token);
        }

        await tx.CommitAsync(token);
        return result.Calculation;
    }

    public async Task<bool> AcceptMarket(Research expected, string digest, MarketAnalysis.Report report, CancellationToken token = default)
    {
        if (expected is not { Active: true, Cancelling: false, Sequence: 1, ContextRead: true, Session: not null } ||
            expected.Id != report.Run || expected.DataVersion != report.Version ||
            expected.InstructionVersion != report.Instructions || expected.MethodologyVersion != report.Method)
        {
            return false;
        }
        using var write = db.BeginWrite();
        await using var tx = await db.Database.BeginTransactionAsync(token);
        await db.LockJournal(ResearchDb.ResearchJournalLock, token);
        var key = Guid.Parse(expected.Id);
        var row = await db.ResearchRuns.FindAsync([key], token);
        var result = await db.MarketResults.FindAsync([key], token);
        if (row == null || !row.Active || row.Cancelling || row.Version != expected.Version || !row.ContextRead ||
            row.CoordinatorSessionId != expected.Session || row.Generation != expected.Generation || row.SequenceNo != 1 ||
            row.DataVersion != report.Version || row.InstructionVersion != report.Instructions || row.MethodologyVersion != report.Method ||
            result == null || result.Snapshot != null || result.CalculationDigest != digest || Hash(result.Calculation) != digest)
        {
            return false;
        }

        var current = Decode((await db.ResearchChanges.FindAsync([row.Version], token))!.State);
        result.Snapshot = JsonSerializer.Serialize(report, Json);
        result.AcceptedAt = DateTime.UtcNow;
        await Save(db, row, current with { Sequence = 2, Stage = 1, MarketDigest = digest, Action = "Рынок принят. Проверяем события" }, token);
        await tx.CommitAsync(token);
        return true;
    }
}
