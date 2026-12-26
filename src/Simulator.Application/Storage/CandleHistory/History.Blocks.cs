using System.Diagnostics;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Simulator.Application.Storage.Database;
using Simulator.Application.Storage.Entities;
using Simulator.Application.Storage.Repositories;

namespace Simulator.Application.Storage.CandleHistory;

internal sealed partial class History
{
    internal CandleMetrics Metrics { get; } = new();
    internal bool Cached => cache?.Enabled == true;

    private static IQueryable<CandleRow> Range(ResearchDb db, string symbol, int minutes, long from, long to, long revision) =>
        from row in db.Set<CandleRow>().AsNoTracking()
        join instrument in InstrumentStore.Query(db, symbol) on row.InstrumentId equals instrument.Id
        where row.Minutes == minutes && row.OpenedAt >= @from && row.OpenedAt < to && row.RevisionId <= revision
        select row;

    private async IAsyncEnumerable<CandleVersion> Direct(string symbol, int minutes, long from, long to,
        long revision, [EnumeratorCancellation] CancellationToken token)
    {
        await using var db = store.Open();
        var rows = Range(db, symbol, minutes, from, to, revision).OrderBy(x => x.OpenedAt).ThenBy(x => x.RevisionId);
        long count = 0;
        try
        {
            await foreach (var row in rows.AsAsyncEnumerable().WithCancellation(token))
            {
                count++;
                yield return new(row.RevisionId, new Minute(symbol, row.OpenedAt, row.ClosedAt, row.AvailableAt,
                    row.Open, row.High, row.Low, row.Close, row.Volume, row.Source));
            }
        }
        finally
        {
            Metrics.Rows(minutes, count);
        }
    }

    private async IAsyncEnumerable<Minute> Stream(string symbol, int minutes, long from, long to, long revision,
        [EnumeratorCancellation] CancellationToken token)
    {
        var started = Stopwatch.GetTimestamp();
        var latest = revision == long.MaxValue;
        try
        {
            if (!Cached || to <= 0 || (from < 0 && from != long.MinValue))
            {
                await foreach (var row in Direct(symbol, minutes, from, to, revision, token))
                {
                    yield return row.Bar;
                }
                yield break;
            }

            if (latest)
            {
                revision = await Revision(token);
            }
            await using var db = store.Open();
            if (from == long.MinValue)
            {
                from = await Range(db, symbol, minutes, from, to, revision).MinAsync(x => (long?)x.OpenedAt, token) ?? to;
            }

            var width = BlockKey.Width(minutes);
            for (var start = from / width * width; start < to; start += 32 * width)
            {
                // Не обрезаем крайние блоки по пользовательскому интервалу.
                var stop = Math.Min(start + 32 * width, ((to - 1) / width + 1) * width);
                var versions = await Range(db, symbol, minutes, start, stop, revision)
                    .GroupBy(x => x.OpenedAt / width)
                    .Select(g => new { Index = g.Key, Last = g.Max(x => x.RevisionId), Count = g.LongCount(),
                        Characters = g.Sum(x => (long)x.Source.Length) })
                    .ToDictionaryAsync(x => x.Index, token);
                CandleMetrics.Count("metadata", minutes);
                for (var at = start; at < stop; at += width)
                {
                    token.ThrowIfCancellationRequested();
                    var info = versions.GetValueOrDefault(at / width);
                    var key = new BlockKey(symbol, minutes, at, info?.Last ?? 0);
                    var weight = 4096 + (info?.Count ?? 0) * 320 + (info?.Characters ?? 0) * 4;
                    var block = await cache!.Read(key, weight, ct => Fill(key, weight, latest, ct), token);
                    if (block == null)
                    {
                        await foreach (var row in Direct(symbol, minutes, Math.Max(at, from), Math.Min(key.End, to), revision, token))
                        {
                            yield return row.Bar;
                        }
                        continue;
                    }
                    foreach (var row in block.Versions)
                    {
                        if (row.Bar.Opened >= from && row.Bar.Opened < to)
                        {
                            yield return row.Bar;
                        }
                    }
                }
            }
        }
        finally
        {
            CandleMetrics.Duration.Record(Stopwatch.GetElapsedTime(started).TotalMilliseconds,
                new KeyValuePair<string, object?>("operation", "history"));
        }
    }

    private async ValueTask<CandleBlock?> Fill(BlockKey key, long weight, bool latest, CancellationToken token)
    {
        // Список ограничен метаданными и резервом фабрики. Объекты Minute неизменяемы.
        var versions = await Direct(key.Symbol, key.Minutes, key.Start, key.End, key.Revision, token).ToArrayAsync(token);
        if ((versions.Length == 0 ? 0 : versions.Max(x => x.Revision)) != key.Revision)
        {
            return null;
        }

        if (latest)
        {
            await using var db = store.Open();
            var current = await Range(db, key.Symbol, key.Minutes, key.Start, key.End, long.MaxValue)
                .MaxAsync(x => (long?)x.RevisionId, token) ?? 0;
            CandleMetrics.Count("metadata", key.Minutes);
            if (current != key.Revision)
            {
                return null;
            }
        }
        var step = key.Minutes * 60000L;
        var present = new bool[(key.End - key.Start) / step];
        foreach (var row in versions)
        {
            present[(row.Bar.Opened - key.Start) / step] = true;
        }
        return new(key, [.. versions], [.. present], weight);
    }
}
