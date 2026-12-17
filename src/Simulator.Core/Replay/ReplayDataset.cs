using Simulator.Core.History;
using Simulator.Core.Indicators;
using Simulator.Core.Signals;

namespace Simulator.Core.Replay;

public sealed record ReplayBatchRequest(string Id, long StartMs, long EndMs, ReplayOptions Options, SignalStrategy Strategy,
    SignalScheduleMode? EntryOverride = null);

public sealed record ReplayBatchResult(string Id, ScheduledReplaySignals Schedule, SeriesResult Replay);

/// <summary>Owns validated history and caches the reusable parts of strategy evaluation.</summary>
public sealed class ReplayDataset
{
    private readonly Candle[] trade;
    private readonly Candle[] mark;
    private readonly ClosedSeries source;
    private readonly SignalStageCache cache = new();
    private readonly IReadOnlyDictionary<long, double> funding;
    private readonly InstrumentRules instrument;
    private readonly IReadOnlyDictionary<long, TradeTickMinute>? ticks;

    public ReplayDataset(HistoricalData history, long startMs, long endMs, long? minuteStart = null,
        string? symbol = null, IReadOnlyList<TradeTickBatch>? tickBatches = null)
        : this(history, startMs, endMs, minuteStart, symbol, tickBatches, includeCandleOpen: false)
    {
    }

    public ReplayDataset(HistoricalData history, long startMs, long endMs, long? minuteStart, string? symbol,
        IReadOnlyList<TradeTickBatch>? tickBatches, bool includeCandleOpen)
    {
        var window = history.Window(startMs, endMs, minuteStart);
        StartMs = startMs;
        EndMs = endMs;
        trade = window.ExecutionTrade;
        mark = window.ExecutionMark;
        source = new(window.Trade, history.Warm, cache);
        funding = history.Funding.ToDictionary();
        instrument = history.Instrument;
        if (tickBatches is { Count: > 0 })
        {
            var offset = (int)((startMs - window.Trade[0].Prices.StartMs) / PreparedReplay.MinuteMs);
            ticks = PreparedReplay.ValidateTickMinutes(new ArraySegment<HistoryBar>(window.Trade, offset, trade.Length), trade,
                startMs, endMs, symbol ?? "", tickBatches, includeCandleOpen);
        }
    }

    public long StartMs { get; }
    public long EndMs { get; }
    public SignalCacheStatistics SignalCache => cache.Statistics;

    public ClosedIndicatorSeries GetSeries(ClosedIndicatorSpec spec) => source.GetSeries(spec);

    public ScheduledReplaySignals Schedule(ReplayBatchRequest request)
    {
        ValidateWindow(request.StartMs, request.EndMs);
        return StrategySignalScheduler.Build(source, request.Strategy, request.Options, request.StartMs, request.EndMs,
            request.EntryOverride);
    }

    public ReplayBatchResult Run(ReplayBatchRequest request)
    {
        var schedule = Schedule(request);
        return new(request.Id, schedule, ReplayEngine.RunSeries(schedule.PrepareReplay(this)));
    }

    public IReadOnlyList<ReplayBatchResult> RunBatch(IEnumerable<ReplayBatchRequest> requests) =>
        Array.AsReadOnly(requests.Select(Run).ToArray());

    internal PreparedReplay Prepare(long start, long end, IReadOnlyList<long> signals, ReplayOptions options, ReplayActionStreams actions)
    {
        ValidateWindow(start, end);
        var first = (int)((start - StartMs) / PreparedReplay.MinuteMs);
        var count = (int)((end - start) / PreparedReplay.MinuteMs);
        return PreparedReplay.FromValidated(trade.AsMemory(first, count), mark.AsMemory(first, count), start, end,
            signals, instrument, options, funding, actions, ticks);
    }

    private void ValidateWindow(long start, long end)
    {
        if (start < StartMs || end > EndMs || start >= end || start % PreparedReplay.MinuteMs != 0 || end % PreparedReplay.MinuteMs != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(start), "Expected an aligned window within the validated dataset.");
        }
    }
}
