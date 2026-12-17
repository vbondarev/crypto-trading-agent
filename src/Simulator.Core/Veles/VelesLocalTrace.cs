using Simulator.Core.Replay;
using Simulator.Core.Signals;

namespace Simulator.Core.Veles;

public sealed record VelesLocalTrace(long TimeMs, Candle Trade, Candle Mark, MinuteState State,
    IReadOnlyList<GridEvent> Executions, IReadOnlyDictionary<ReplaySignalStage, SignalStageSnapshot>? Signals)
{
    public static VelesLocalTrace? Capture(PreparedReplay input, long timeMs, ScheduledReplaySignals? signals = null)
    {
        var start = input.Trade[0].StartMs;
        var delta = timeMs - start;
        if (delta <= 0 || delta % PreparedReplay.MinuteMs != 0 || delta / PreparedReplay.MinuteMs > input.Trade.Length)
        {
            return null;
        }

        var index = (int)(delta / PreparedReplay.MinuteMs) - 1;
        var current = new List<GridEvent>();
        GridEvent[] events = [];
        var result = ReplayEngine.RunObserved(input, current.Add, minute =>
        {
            if (minute.TimeMs == timeMs)
            {
                events = current.ToArray();
            }

            current.Clear();
        });
        return new(timeMs, input.Trade[index], input.Mark[index], result.Minutes[index], Array.AsReadOnly(events), signals?.Describe(timeMs));
    }
}
