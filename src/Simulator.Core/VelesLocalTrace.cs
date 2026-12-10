namespace Simulator.Core;

public sealed record VelesLocalTrace(long TimeMs, Candle Trade, Candle Mark, MinuteState State,
    IReadOnlyList<GridEvent> Executions, IReadOnlyDictionary<ReplaySignalStage, SignalStageSnapshot>? Signals)
{
    public static VelesLocalTrace? Capture(PreparedReplay input, long timeMs, ScheduledReplaySignals? signals = null)
    {
        var start = input.Trade[0].StartMs;
        var delta = timeMs - start;
        if (delta <= 0 || delta % PreparedReplay.MinuteMs != 0 || delta / PreparedReplay.MinuteMs > input.Trade.Length)
            return null;

        var index = (int)(delta / PreparedReplay.MinuteMs) - 1;
        var events = new List<GridEvent>();
        var result = ReplayEngine.RunSeries(input, item =>
        {
            if (item.TimeMs == timeMs || item.BarStartMs == timeMs - PreparedReplay.MinuteMs)
                events.Add(item);
        });
        return new(timeMs, input.Trade[index], input.Mark[index], result.Minutes[index], events.AsReadOnly(), signals?.Describe(timeMs));
    }
}
