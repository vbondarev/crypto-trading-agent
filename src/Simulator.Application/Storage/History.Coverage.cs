using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Simulator.Application.Storage;

internal sealed partial class History
{
    internal async IAsyncEnumerable<Minute> Read(string symbol, long from, long to, long revision, [EnumeratorCancellation] CancellationToken token,
        long? end = null, long? decision = null, int minutes = 1)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        Minute? selected = null;
        await foreach (var item in Versions(symbol, from, to, revision, token, all: end.HasValue, minutes: minutes))
        {
            if (MarketInput.Check(item, symbol, now, minutes) == null)
            {
                if (!end.HasValue)
                {
                    yield return item;
                    continue;
                }

                if (selected != null && item.Opened != selected.Opened)
                {
                    yield return selected;
                    selected = null;
                }

                // Для решения нужна уже опубликованная версия. В описании при отсутствии
                // таких версий допустима первая зафиксированная финализация, но не её поправки.
                if (decision.HasValue && item.Available >= decision.Value)
                {
                    continue;
                }

                if (selected == null || (item.Available < end.Value &&
                    (selected.Available >= end.Value || item.Available >= selected.Available)) ||
                    (selected.Available >= end.Value && item.Available < selected.Available))
                {
                    selected = item;
                }
            }
        }

        if (selected != null)
        {
            yield return selected;
        }
    }

    internal async Task<long> Revision(CancellationToken token = default)
    {
        await using var db = store.Open();
        return await db.Set<CandleRow>().MaxAsync(c => (long?)c.RevisionId, token) ?? 0;
    }

    private async IAsyncEnumerable<Minute> Versions(string symbol, long from, long to, long revision, [EnumeratorCancellation] CancellationToken token,
        IncrementalHash? digest = null, bool all = false, int minutes = 1)
    {
        await using var db = store.Open();
        var rows = from row in db.Set<CandleRow>().AsNoTracking()
                   join instrument in db.Instruments(symbol) on row.InstrumentId equals instrument.Id
                   where row.Minutes == minutes && row.OpenedAt >= @from && row.OpenedAt < to && row.RevisionId <= revision
                   orderby row.OpenedAt, row.RevisionId
                   select row;
        Minute? previous = null;
        await foreach (var row in rows.AsAsyncEnumerable().WithCancellation(token))
        {
            token.ThrowIfCancellationRequested();
            var bar = new Minute(symbol, row.OpenedAt, row.ClosedAt, row.AvailableAt,
                row.Open, row.High, row.Low, row.Close, row.Volume, row.Source);
            if (digest != null)
            {
                digest.AppendData(JsonSerializer.SerializeToUtf8Bytes(bar, ResearchStore.Json));
                digest.AppendData("\n"u8);
            }

            if (previous != null && (all || previous.Opened != bar.Opened))
            {
                yield return previous;
            }

            previous = bar;
        }

        if (previous != null)
        {
            yield return previous;
        }
    }

    internal static async IAsyncEnumerable<(long From, long To)> Gaps(IAsyncEnumerable<Minute> candles, long from, long to)
    {
        await foreach (var item in candles)
        {
            if (item.Opened > from)
            {
                yield return (from, item.Opened);
            }

            from = item.Closed;
        }

        if (from < to)
        {
            yield return (from, to);
        }
    }

    internal static IEnumerable<(long From, long To)> Gaps(IEnumerable<Minute> candles, long from, long to)
    {
        foreach (var item in candles)
        {
            if (item.Opened > from)
            {
                yield return (from, item.Opened);
            }

            from = item.Closed;
        }

        if (from < to)
        {
            yield return (from, to);
        }
    }
}
