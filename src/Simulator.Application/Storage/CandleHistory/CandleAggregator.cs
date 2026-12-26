using System.Runtime.CompilerServices;

namespace Simulator.Application.Storage.CandleHistory;

internal static class CandleAggregator
{
    internal static async IAsyncEnumerable<Minute> Aggregate(IAsyncEnumerable<Minute> rows, long scale, long? decision,
        [EnumeratorCancellation] CancellationToken token = default)
    {
        var bucket = new List<Minute>();
        await foreach (var row in rows.WithCancellation(token))
        {
            if (row.Opened % scale == 0)
            {
                bucket.Clear();
            }

            bucket.Add(row);
            if (row.Closed % scale == 0)
            {
                foreach (var result in Aggregate(bucket, scale, decision))
                {
                    yield return result;
                }

                bucket.Clear();
            }
        }
    }

    internal static IEnumerable<Minute> Aggregate(IEnumerable<Minute> rows, long scale, long? decision)
    {
        Minute? first = null;
        long count = 0;
        foreach (var row in rows)
        {
            if (row.Opened % scale == 0)
            {
                first = row;
                count = 1;
            }
            else if (first != null && first.Closed == row.Opened)
            {
                first = first with
                {
                    High = Math.Max(first.High!.Value, row.High!.Value),
                    Low = Math.Min(first.Low!.Value, row.Low!.Value),
                    Close = row.Close,
                    Closed = row.Closed,
                    Volume = first.Volume + row.Volume,
                    Available = Math.Max(first.Available, row.Available),
                };
                count++;
            }
            else
            {
                first = null;
            }

            if (first != null && count * 60000 == scale)
            {
                if (decision == null || first.Available < decision)
                {
                    yield return first;
                }

                first = null;
            }
        }
    }
}
