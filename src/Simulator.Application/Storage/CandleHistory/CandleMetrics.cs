using System.Diagnostics.Metrics;

namespace Simulator.Application.Storage.CandleHistory;

internal sealed class CandleMetrics
{
    internal static readonly Meter Meter = new("Simulator.Candles");
    private static readonly Counter<long> Counts = Meter.CreateCounter<long>("candles.events");
    internal static readonly Histogram<double> Duration = Meter.CreateHistogram<double>("candles.duration", "ms");

    private long minutesRead, hoursRead, jsonMinutes, jsonHours, bytes;
    internal long MinutesRead => Interlocked.Read(ref minutesRead);
    internal long HoursRead => Interlocked.Read(ref hoursRead);
    internal long JsonMinutes => Interlocked.Read(ref jsonMinutes);
    internal long JsonHours => Interlocked.Read(ref jsonHours);
    internal long JsonBytes => Interlocked.Read(ref bytes);

    internal static void Count(string name, int minutes, long value = 1) =>
        Counts.Add(value, new KeyValuePair<string, object?>("event", name), new KeyValuePair<string, object?>("minutes", minutes));

    internal void Rows(int minutes, long count)
    {
        Interlocked.Add(ref (minutes == 1 ? ref minutesRead : ref hoursRead), count);
        Count("rows", minutes, count);
    }

    internal void Snapshot(long edge, int count, long size)
    {
        Interlocked.Add(ref (edge < 0 ? ref jsonMinutes : ref jsonHours), count);
        Interlocked.Add(ref bytes, size);
        Count("snapshot.rows", edge < 0 ? 1 : 60, count);
        Count("snapshot.bytes", edge < 0 ? 1 : 60, size);
    }
}
