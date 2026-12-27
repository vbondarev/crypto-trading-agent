using Microsoft.EntityFrameworkCore;
using Simulator.Persistence.Database;
using Simulator.Persistence.Entities;

namespace Simulator.Persistence.Repositories;

using Research = Simulator.Contracts.Studies.Research;

internal sealed partial class ResearchStore
{
    public async Task<string?> Technical(string id, string digest, CancellationToken token)
    {
        var key = Guid.Parse(id);
        var body = await db.TechnicalResults.AsNoTracking().Where(r => r.RunId == key && r.Digest == digest)
            .Select(r => r.Report).SingleOrDefaultAsync(token);
        return body != null && Hash(body) == digest ? body : null;
    }

    public async Task<bool> AcceptTechnical(Research expected, string json, CancellationToken token)
    {
        if (expected is not { Active: true, Cancelling: false, Sequence: 2, ContextRead: true, Session: not null,
            MarketDigest: not null, NewsDigest: not null, DataVersion: not null, TechnicalDigest: null })
        {
            return false;
        }
        var digest = Hash(json);
        using var write = db.BeginWrite();
        await using var tx = await db.Database.BeginTransactionAsync(token);
        await db.LockJournal(ResearchDb.ResearchJournalLock, token);
        var key = Guid.Parse(expected.Id);
        var row = await db.ResearchRuns.FindAsync([key], token);
        if (row == null || !row.Active || row.Cancelling || row.Version != expected.Version || !row.ContextRead ||
            row.CoordinatorSessionId != expected.Session || row.Generation != expected.Generation ||
            row.SequenceNo != 2 || row.DataVersion != expected.DataVersion || row.MarketDigest != expected.MarketDigest)
        {
            return false;
        }
        var current = Decode((await db.ResearchChanges.FindAsync([row.Version], token))!.State);
        if (current.NewsDigest != expected.NewsDigest || current.TechnicalDigest != null)
        {
            return false;
        }
        db.TechnicalResults.Add(new TechnicalEntity { RunId = key, Report = json, Digest = digest });
        await Save(db, row, current with { TechnicalDigest = digest, Stage = 3, Done = null, Total = null,
            Action = "Формируем общий вывод" }, token);
        await tx.CommitAsync(token);
        return true;
    }
}
