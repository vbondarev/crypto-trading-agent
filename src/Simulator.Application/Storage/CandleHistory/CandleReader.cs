using System.Runtime.CompilerServices;
using Simulator.Application.Storage.Repositories;

namespace Simulator.Application.Storage.CandleHistory;

internal sealed class CandleReader(IHistoryReader source, CandleMetrics metrics, ICandleCache? cache = null) : ICandleReader
{
    public bool Cached => cache?.Enabled == true;
    internal CandleMetrics Metrics => metrics;

    internal Task<long> Revision(CancellationToken token = default) => source.Revision(token);

    public async IAsyncEnumerable<Minute> Read(string symbol, long from, long to, long revision, [EnumeratorCancellation] CancellationToken token,
        long? end = null, long? decision = null, int minutes = 1)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        Minute? selected = null;
        var rows = source.Stream(symbol, minutes, from, to, revision, token);
        await foreach (var item in end.HasValue ? rows : Latest(rows, token))
        {
            token.ThrowIfCancellationRequested();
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

    // Для исторических признаков фиксируем первую валидную публикацию. Поздняя
    // редакция той же минуты не может изменить уже размеченный префикс.
    internal async IAsyncEnumerable<Minute> FirstPublished(string symbol, long from, long to, long revision,
        [EnumeratorCancellation] CancellationToken token)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        Minute? earliest = null;
        await foreach (var item in source.Stream(symbol, 1, from, to, revision, token))
        {
            token.ThrowIfCancellationRequested();
            if (earliest != null && item.Opened != earliest.Opened)
            {
                yield return earliest;
                earliest = null;
            }
            // При равном времени доступности сохраняем меньшую ревизию.
            if (item.Available < to && (earliest == null || item.Available < earliest.Available) &&
                MarketInput.Check(item, symbol, now, 1) == null)
            {
                earliest = item;
            }
        }
        if (earliest != null)
        {
            yield return earliest;
        }
    }

    // Исходный поток упорядочен по времени открытия и номеру ревизии.
    internal static async IAsyncEnumerable<Minute> Latest(IAsyncEnumerable<Minute> rows,
        [EnumeratorCancellation] CancellationToken token)
    {
        Minute? previous = null;
        await foreach (var bar in rows.WithCancellation(token))
        {
            token.ThrowIfCancellationRequested();
            if (previous != null && previous.Opened != bar.Opened)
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
}
