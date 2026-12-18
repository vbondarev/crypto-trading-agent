using System.Collections.ObjectModel;
using Simulator.Core.History;
using Simulator.Core.Indicators;
using Simulator.Core.Replay;

namespace Simulator.Core.Signals;

public sealed class ScheduledReplaySignals
{
    private readonly ReplayOptions options;
    private readonly long startMs;
    private readonly long endMs;
    private readonly bool legacyAddUsesExitSignals;

    internal ScheduledReplaySignals(long startMs, long endMs, ReplayOptions options, bool allowLegacyReentry,
        bool legacyAddUsesExitSignals, Dictionary<ReplaySignalStage, ScheduledSignalStage> stages)
    {
        this.startMs = startMs;
        this.endMs = endMs;
        this.legacyAddUsesExitSignals = legacyAddUsesExitSignals;
        var grid = options.Grid;
        if (grid is not null)
        {
            grid = grid with { Offsets = grid.Offsets.ToArray(), Weights = grid.Weights.ToArray() };
        }

        if (allowLegacyReentry)
        {
            grid = (grid ?? new([0], [1])) with { AllowEntryOnExitBar = true };
        }

        this.options = options with
        {
            Grid = grid,
            PartialExit = options.PartialExit is { } partial ? partial with { Takes = partial.Takes.ToArray() } : null,
        };
        Stages = new ReadOnlyDictionary<ReplaySignalStage, ScheduledSignalStage>(stages);
    }

    public IReadOnlyDictionary<ReplaySignalStage, ScheduledSignalStage> Stages { get; }

    public IReadOnlyDictionary<ReplaySignalStage, SignalStageSnapshot> Describe(long timeMs)
    {
        if (timeMs <= startMs || timeMs > endMs)
        {
            throw new ArgumentOutOfRangeException(nameof(timeMs), "Diagnostic minute is outside the replay period.");
        }

        return Stages.ToDictionary(pair => pair.Key, pair => pair.Value.Describe(timeMs));
    }

    public PreparedReplay PrepareReplay(IReadOnlyList<Candle> trade, IReadOnlyList<Candle> mark, InstrumentRules instrument,
        IReadOnlyDictionary<long, double>? funding = null) =>
        new(trade, mark, startMs, endMs, StageEvents(ReplaySignalStage.Entry), instrument, options, funding, Actions());

    public PreparedReplay PrepareReplay(ReplayDataset dataset) =>
        dataset.Prepare(startMs, endMs, StageEvents(ReplaySignalStage.Entry), options, Actions());

    public PreparedReplay PrepareReplay(IReadOnlyList<HistoryBar> trade, IReadOnlyList<Candle> mark,
        InstrumentRules instrument, IReadOnlyDictionary<long, double>? funding, string symbol,
        IReadOnlyList<TradeTickBatch> tickBatches) =>
        new(trade, mark, startMs, endMs, StageEvents(ReplaySignalStage.Entry), instrument, options, funding, Actions(),
            symbol, tickBatches);

    private ReplayActionStreams Actions()
    {
        var add = !Stages.ContainsKey(ReplaySignalStage.Add) && legacyAddUsesExitSignals && options.Grid?.Mode == GridCode.Signal
            ? ReplaySignalStage.Exit : ReplaySignalStage.Add;
        return new(StageEvents(add).ToArray(), StageEvents(ReplaySignalStage.Exit).ToArray(),
            StageEvents(ReplaySignalStage.Stop).ToArray());
    }

    private IReadOnlyList<long> StageEvents(ReplaySignalStage stage) =>
        Stages.TryGetValue(stage, out var data) ? data.Events : [];
}
