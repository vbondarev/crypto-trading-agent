using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace Simulator.Application.Storage;

internal sealed partial class ResearchStore
{
    internal async Task PinHours(string id, string symbol, long edge, Minute[] rows, CancellationToken token = default)
    {
        await using var db = Open();
        await using var tx = await db.Database.BeginTransactionAsync(token);
        await db.LockJournal(-1, token);
        var key = Guid.Parse(id);
        var instrument = await db.Resolve(symbol, token);
        if (await db.Set<InputRow>().FindAsync([key, instrument.Id, edge], token) == null)
        {
            db.Add(new InputRow
            {
                RunId = key, InstrumentId = instrument.Id, EdgeAt = edge, InputBody = JsonSerializer.Serialize(rows, Json),
            });
            await db.SaveChangesAsync(token);
        }

        await tx.CommitAsync(token);
    }

    internal async Task<Minute[]?> Hours(string id, string symbol, long edge, CancellationToken token)
    {
        await using var db = Open();
        var key = Guid.Parse(id);
        var body = await db.Set<InputRow>().Where(x => x.RunId == key && x.EdgeAt == edge &&
            db.Instruments(symbol).Any(i => i.Id == x.InstrumentId)).Select(x => x.InputBody).SingleOrDefaultAsync(token);
        return body == null ? null : JsonSerializer.Deserialize<Minute[]>(body, Json)!;
    }

    internal async Task<List<Minute>> Earlier(string id, string symbol, CancellationToken token = default)
    {
        await using var db = Open();
        var key = Guid.Parse(id);
        return (await db.Set<InputRow>().Where(x => x.RunId == key && db.Instruments(symbol).Any(i => i.Id == x.InstrumentId))
            .OrderBy(x => x.EdgeAt).Select(x => x.InputBody).ToListAsync(token))
            .SelectMany(body => JsonSerializer.Deserialize<Minute[]>(body, Json)!).ToList();
    }
}
