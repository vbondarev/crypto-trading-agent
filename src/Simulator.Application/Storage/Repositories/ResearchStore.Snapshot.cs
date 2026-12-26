using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using Simulator.Application.Studies;
using Simulator.Application.Storage.Database;
using Simulator.Application.Storage.Entities;

namespace Simulator.Application.Storage.Repositories;

using Research = Simulator.Contracts.Studies.Research;

internal sealed partial class ResearchStore
{
    internal async Task<string?> Snapshot(string id, string owner, CancellationToken token = default)
    {
        await using var db = Open();
        if (!Guid.TryParseExact(id, "N", out var key))
        {
            return null;
        }

        return await (from result in db.Set<ResultRow>()
                join run in Runs(db, owner) on result.RunId equals run.Id
                where run.Id == key && !run.Active && run.Status == "MarketReady" && run.MarketDigest == result.CalculationDigest
                select result.Snapshot).SingleOrDefaultAsync(token);
    }

    internal async Task<string?> Calculation(string id, CancellationToken token = default)
    {
        await using var db = Open();
        return (await db.Set<ResultRow>().FindAsync([Guid.Parse(id)], token))?.Calculation;
    }

    internal async Task SaveCalculation(string id, string json, CancellationToken token = default)
    {
        await using var db = Open();
        await using var tx = await db.Database.BeginTransactionAsync(token);
        await db.LockJournal(ResearchDb.ResearchJournalLock, token);
        var key = Guid.Parse(id);
        if (await db.Set<RunRow>().AnyAsync(r => r.Id == key && r.Active && !r.Cancelling, token) && await db.Set<ResultRow>().FindAsync([key], token) == null)
        {
            db.Add(new ResultRow
            {
                RunId = key, CalculationDigest = Hash(json), Calculation = json, CalculatedAt = DateTime.UtcNow,
            });
            await db.SaveChangesAsync(token);
        }

        await tx.CommitAsync(token);
    }

    internal async Task<bool> AcceptMarket(Research expected, string digest, MarketAnalysis.Report report, CancellationToken token = default)
    {
        if (expected is not { Active: true, Cancelling: false, Sequence: 1, ContextRead: true, Session: not null } ||
            expected.Id != report.Run || expected.DataVersion != report.Version ||
            expected.InstructionVersion != report.Instructions || expected.MethodologyVersion != report.Method)
        {
            return false;
        }
        await using var db = Open();
        await using var tx = await db.Database.BeginTransactionAsync(token);
        await db.LockJournal(ResearchDb.ResearchJournalLock, token);
        var key = Guid.Parse(expected.Id);
        var row = await db.Set<RunRow>().FindAsync([key], token);
        var result = await db.Set<ResultRow>().FindAsync([key], token);
        if (row == null || !row.Active || row.Cancelling || row.Version != expected.Version || !row.ContextRead ||
            row.CoordinatorSessionId != expected.Session || row.Generation != expected.Generation || row.SequenceNo != 1 ||
            row.DataVersion != report.Version || row.InstructionVersion != report.Instructions || row.MethodologyVersion != report.Method ||
            result == null || result.Snapshot != null || result.CalculationDigest != digest || Hash(result.Calculation) != digest)
        {
            return false;
        }

        var current = Decode((await db.Set<ChangeRow>().FindAsync([row.Version], token))!.State);
        result.Snapshot = JsonSerializer.Serialize(report, Json);
        result.AcceptedAt = DateTime.UtcNow;
        await Save(db, row, current with { Sequence = 2, Stage = 1, MarketDigest = digest, Action = "Рынок принят. Проверяем события" }, token);
        await tx.CommitAsync(token);
        return true;
    }
}
