using System.Runtime.CompilerServices;

namespace Simulator.Application.Storage.CandleHistory;

internal static class CandleCoverage
{
    // В резерве и кэше каждая закрытая свеча представлена один раз.
    internal static bool Complete(int count, long from, long to, int minutes) =>
        count == (to - from) / (minutes * 60000L);

    internal static async IAsyncEnumerable<(long From, long To)> Gaps(IAsyncEnumerable<Minute> candles, long from, long to,
        [EnumeratorCancellation] CancellationToken token = default)
    {
        await foreach (var item in candles.WithCancellation(token))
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
