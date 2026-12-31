using Simulator.Core.History;

namespace Simulator.Core.Replay;

public sealed class PreparedReplay
{
    public const long MinuteMs = 60_000;
    private readonly ReadOnlyMemory<Candle> trade;
    private readonly ReadOnlyMemory<Candle> mark;
    private readonly Dictionary<long, double> funding = new();
    private readonly HashSet<long> adds;
    private readonly HashSet<long> exits;
    private readonly HashSet<long> stops;
    private readonly IReadOnlyDictionary<long, TradeTickMinute>? tradeTickMinutes;

    public PreparedReplay(IReadOnlyList<Candle> trade, IReadOnlyList<Candle> mark, long startMs, long endMs,
        long signalMs, InstrumentRules instrument, ReplayOptions options)
        : this(trade, mark, startMs, endMs, [signalMs], instrument, options) { }

    public PreparedReplay(IReadOnlyList<Candle> trade, IReadOnlyList<Candle> mark, long startMs, long endMs,
        IReadOnlyList<long> signals, InstrumentRules instrument, ReplayOptions options)
        : this(trade, mark, startMs, endMs, signals, instrument, options, null) { }

    public PreparedReplay(IReadOnlyList<Candle> trade, IReadOnlyList<Candle> mark, long startMs, long endMs,
        IReadOnlyList<long> signals, InstrumentRules instrument, ReplayOptions options,
        IReadOnlyDictionary<long, double>? funding)
        : this(trade, mark, startMs, endMs, signals, instrument, options, funding, null) { }

    public PreparedReplay(IReadOnlyList<Candle> trade, IReadOnlyList<Candle> mark, long startMs, long endMs,
        IReadOnlyList<long> signals, InstrumentRules instrument, ReplayOptions options,
        IReadOnlyDictionary<long, double>? funding, ReplayActionStreams? actions)
        : this(trade.ToArray(), mark.ToArray(), startMs, endMs, signals, instrument, options, funding, actions, false, null) { }

    internal static PreparedReplay FromValidated(ReadOnlyMemory<Candle> trade, ReadOnlyMemory<Candle> mark, long startMs,
        long endMs, IReadOnlyList<long> signals, InstrumentRules instrument, ReplayOptions options,
        IReadOnlyDictionary<long, double>? funding, ReplayActionStreams? actions,
        IReadOnlyDictionary<long, TradeTickMinute>? tickMinutes = null) =>
        new(trade, mark, startMs, endMs, signals, instrument, options, funding, actions, true, tickMinutes);

    private PreparedReplay(ReadOnlyMemory<Candle> trade, ReadOnlyMemory<Candle> mark, long startMs, long endMs,
        IReadOnlyList<long> signals, InstrumentRules instrument, ReplayOptions options, IReadOnlyDictionary<long, double>? funding,
        ReplayActionStreams? actions, bool validated, IReadOnlyDictionary<long, TradeTickMinute>? tickMinutes)
    {
        ValidateOptions(instrument, options);
        if (startMs < 0 || startMs % MinuteMs != 0 || endMs % MinuteMs != 0 || endMs <= startMs)
        {
            throw new ArgumentException("Начало и конец окна должны быть последовательными границами минут.");
        }

        SignalTimes = signals.Distinct().Order().ToArray();
        if (SignalTimes.Any(time => time < startMs || time > endMs || time % MinuteMs != 0))
        {
            throw new ArgumentException("Сигнал должен приходиться на границу минуты в окне прогона.", nameof(signals));
        }

        adds = CopyActions(actions?.Adds, startMs, endMs);
        exits = CopyActions(actions?.Exits, startMs, endMs);
        stops = CopyActions(actions?.Stops, startMs, endMs);
        if (options.Calculation == "Tick Data" && (adds.Count != 0 || exits.Count != 0 || stops.Count != 0))
        {
            throw new NotSupportedException("Tick Data не поддерживает сигнальные доборы и выходы.");
        }

        if (stops.Count != 0 && options.SignalStop is null)
        {
            throw new ArgumentException("Сигналы защиты требуют настройки сигнального стопа.", nameof(actions));
        }

        if (trade.Length != (endMs - startMs) / MinuteMs || mark.Length != trade.Length)
        {
            throw new ArgumentException("Ряды Trade и Mark должны полностью покрывать окно прогона.");
        }

        this.trade = trade;
        this.mark = mark;
        tradeTickMinutes = tickMinutes;
        if (!validated)
        {
            for (var i = 0; i < trade.Length; i++)
            {
                var timestamp = startMs + i * MinuteMs;
                ValidateCandle(trade.Span[i], timestamp, nameof(trade));
                ValidateCandle(mark.Span[i], timestamp, nameof(mark));
            }
        }

        if (funding is not null)
        {
            foreach (var (timestamp, rate) in funding)
            {
                if (!double.IsFinite(rate))
                {
                    throw new ArgumentException($"Неконечная ставка funding на {timestamp}.", nameof(funding));
                }

                if (timestamp >= startMs && timestamp < endMs && timestamp % MinuteMs == 0)
                {
                    this.funding.Add(timestamp, rate);
                }
            }
        }

        var grid = options.Grid;
        Grid = grid is null ? new GridOptions([0], [1])
            : grid with { Offsets = grid.Offsets.ToArray(), Weights = grid.Weights.ToArray() };
        Instrument = instrument;
        Options = options;
        Partial = options.PartialExit is { } partial ? partial with { Takes = partial.Takes.ToArray() } : null;
        RemainingShares = Partial is { } plan ? BuildRemainingShares(plan.Takes) : [];
    }

    public PreparedReplay(IReadOnlyList<HistoryBar> trade, IReadOnlyList<Candle> mark, long startMs, long endMs,
        IReadOnlyList<long> signals, InstrumentRules instrument, ReplayOptions options,
        IReadOnlyDictionary<long, double>? funding, ReplayActionStreams? actions, string symbol,
        IReadOnlyList<TradeTickBatch> tickBatches)
        : this(trade.Select(bar => bar.Prices).ToArray(), mark, startMs, endMs, signals, instrument, options, funding, actions)
    {
        tradeTickMinutes = ValidateTickMinutes(trade, this.trade.Span, startMs, endMs, symbol, tickBatches, options.Calculation == "Tick Data");
    }

    internal static IReadOnlyDictionary<long, TradeTickMinute>? ValidateTickMinutes(IReadOnlyList<HistoryBar> trade,
        ReadOnlySpan<Candle> prices, long startMs, long endMs, string symbol, IReadOnlyList<TradeTickBatch> tickBatches, bool includeCandleOpen = false)
    {
        if (string.IsNullOrWhiteSpace(symbol))
        {
            throw new ArgumentException("Для проверки сделок нужен рынок Trade.", nameof(symbol));
        }

        ArgumentNullException.ThrowIfNull(tickBatches);
        if (tickBatches.Count == 0)
        {
            return null;
        }

        var minutes = new Dictionary<long, TradeTickMinute>();
        foreach (var batch in tickBatches)
        {
            var time = batch.StartMs;
            if (time < startMs || time >= endMs || time % MinuteMs != 0 || minutes.ContainsKey(time))
            {
                throw new InvalidDataException($"Trade ticks {time}: минута вне окна или дублируется.");
            }

            var index = (int)((time - startMs) / MinuteMs);
            var source = trade[index];
            if (source.Prices != prices[index])
            {
                throw new InvalidDataException($"Trade ticks {time}: исходная свеча изменилась при подготовке.");
            }

            minutes.Add(time, new(symbol, source, batch.Trades, includeCandleOpen));
        }
        return minutes;
    }

    internal TradeTickMinute? TradeTicksAt(long time) => tradeTickMinutes?.GetValueOrDefault(time);
    internal ReadOnlySpan<Candle> Trade => trade.Span;
    internal ReadOnlySpan<Candle> Mark => mark.Span;
    private long[] SignalTimes { get; }
    internal ReadOnlySpan<long> Signals => SignalTimes;
    public InstrumentRules Instrument { get; }
    internal ReplayOptions Options { get; }
    internal GridOptions Grid { get; }
    internal PartialExitOptions? Partial { get; }
    internal double[] RemainingShares { get; }
    internal bool HasAdd(long time) => adds.Contains(time);
    internal bool HasExit(long time) => exits.Contains(time);
    internal bool HasStop(long time) => stops.Contains(time);
    internal bool TryFunding(long timestamp, out double rate) => funding.TryGetValue(timestamp, out rate);

    private static void ValidateOptions(InstrumentRules instrument, ReplayOptions options)
    {
        ValidateOptions(options);
        ValidateInstrument(instrument);
    }

    public static void ValidateOptions(ReplayOptions options)
    {
        if (options.Calculation is not ("Full Candle" or "Candle" or "Tick Data") || options.Side is not ("LONG" or "SHORT")
            || options.Exit is not ("fixed" or "signal" or "partial" or "reference"))
        {
            throw new NotSupportedException("Поддерживается свечной LONG или SHORT с фиксированным, сигнальным или частичным выходом.");
        }

        ValidatePartial(options);
        if (options.Calculation == "Tick Data"
            && (options.Side != "LONG" || options.Exit != "partial" || !options.NextOpen
                || options.FirstOrderOffset != 0 || options.Stop is not null || options.SignalStop is not null
                || options.StopClose || options.PartialExit?.BreakEven is not null
                || options.Grid is not { Mode: GridCode.Custom, OneFill: false }))
        {
            throw new NotSupportedException("Tick Data требует LONG, рыночный вход, CUSTOM и частичный выход без стопов.");
        }

        if ((options.Stop is { } stop && !Positive(stop))
            || options.StopBasis is not ("anchor_additive" or "last_fill_percent")
            || (options.SignalTakeThreshold is { } take && !NonNegative(take))
            || (options.SignalStop?.Offset is { } offset && (!double.IsFinite(offset) || offset is <= -1 or >= 1 or 0)))
        {
            throw new ArgumentException("Недопустимый стоп или порог сигнального выхода.", nameof(options));
        }

        if (!NonNegative(options.FirstOrderOffset) || options.Side == "LONG" && options.FirstOrderOffset >= 1)
        {
            throw new ArgumentException("Недопустимое смещение первого ордера.", nameof(options));
        }

        if (options.Grid is { } grid)
        {
            ValidateGrid(grid);
        }

        if (!double.IsFinite(options.Slippage) || !double.IsFinite(options.Reinvest) || options.Reinvest is < 0 or > 1)
        {
            throw new ArgumentException("Некорректное проскальзывание или доля реинвестирования.", nameof(options));
        }

        if (!Positive(options.Budget) || !Positive(options.Leverage) || !Positive(options.Budget * options.Leverage)
            || !NonNegative(options.MakerFee) || !NonNegative(options.TakerFee) || !NonNegative(options.TakeProfit))
        {
            throw new ArgumentException("Некорректный бюджет, плечо, комиссия или тейк.", nameof(options));
        }
    }

    private static void ValidateInstrument(InstrumentRules instrument)
    {
        if (instrument.PriceScale is < 0 or > 15)
        {
            throw new ArgumentException("Недопустимая точность цены.", nameof(instrument));
        }

        if (instrument.PriceTick <= 0 || instrument.PriceTick.Scale > 15 || !Positive(instrument.QuantityStep)
            || !NonNegative(instrument.MinimumQuantity) || !NonNegative(instrument.MinimumNotional))
        {
            throw new ArgumentException("Некорректные шаги или биржевые минимумы.", nameof(instrument));
        }
    }

    private static double[] BuildRemainingShares(TakeProfitLevel[] takes)
    {
        var shares = takes.Select(take => take.Share).ToArray();
        var remaining = new double[shares.Length];
        for (var i = 0; i < remaining.Length; i++)
        {
            remaining[i] = ReplayGrid.SumWeights(shares.AsSpan(i));
        }

        return remaining;
    }

    private static void ValidatePartial(ReplayOptions options)
    {
        if (options.Exit != "partial")
        {
            if (options.PartialExit is not null)
            {
                throw new ArgumentException("Уровни тейков доступны только для частичного выхода.", nameof(options));
            }

            return;
        }

        if (options.PartialExit?.Takes is not { Length: >= 1 and <= 40 } takes)
        {
            throw new ArgumentException("Нужны от одного до сорока уровней тейка.", nameof(options));
        }

        double previous = 0;
        foreach (var take in takes)
        {
            if (take is null || !double.IsFinite(take.Offset) || take.Offset <= previous || take.Offset >= 1
                || !double.IsFinite(take.Share) || take.Share is <= 0 or > 1)
            {
                throw new ArgumentException("Недопустимый уровень частичного тейка.", nameof(options));
            }

            previous = take.Offset;
        }
        if (Math.Abs(BuildRemainingShares(takes)[0] - 1) > 1e-9)
        {
            throw new ArgumentException("Сумма долей частичного тейка должна равняться единице.", nameof(options));
        }

        if (options.PartialExit.BreakEven is { } protection &&
            (takes.Length < 2 || protection.Basis is not ("average" or "take_profit")
             || !double.IsFinite(protection.Offset) || protection.Offset is <= -1 or >= 1))
        {
            throw new ArgumentException("Недопустимые параметры безубытка.", nameof(options));
        }
    }

    private static HashSet<long> CopyActions(long[]? source, long start, long end)
    {
        if (source is null)
        {
            return [];
        }

        var result = new HashSet<long>();
        foreach (var time in source)
        {
            if (time < start || time > end || time % MinuteMs != 0)
            {
                throw new ArgumentException($"Действие вне границ минутного окна: {time}.");
            }

            result.Add(time);
        }
        return result;
    }

    private static void ValidateGrid(GridOptions grid)
    {
        if (grid.Mode is not (GridCode.Simple or GridCode.Custom or GridCode.Signal) || grid.MaxRestingLimits is < 1
            || grid.PullUp is { } pullUp && !Positive(pullUp)
            || grid.LimitEntryPriority is not ("fill" or "pull_up")
            || grid.Offsets is not { Length: > 0 } || grid.Weights is null
            || grid.Weights.Length != grid.Offsets.Length || grid.Offsets[0] != 0
            || grid.Weights.Any(weight => !Positive(weight)))
        {
            throw new ArgumentException("Недопустимые параметры сетки.", nameof(grid));
        }

        for (var i = 1; i < grid.Offsets.Length; i++)
        {
            if (!NonNegative(grid.Offsets[i]) || grid.Offsets[i] < grid.Offsets[i - 1])
            {
                throw new ArgumentException("Смещения сетки должны возрастать или совпадать.", nameof(grid));
            }
        }
    }

    internal static void ValidateCandle(Candle candle, long expectedTimestamp, string series)
    {
        if (candle.StartMs != expectedTimestamp)
        {
            throw new ArgumentException($"Ожидалась свеча с началом {expectedTimestamp}.", series);
        }

        if (!Positive(candle.Low) || !double.IsFinite(candle.High)
            || !(candle.Low <= candle.Open && candle.Open <= candle.High
                && candle.Low <= candle.Close && candle.Close <= candle.High))
        {
            throw new ArgumentException($"Недопустимые цены свечи {expectedTimestamp}.", series);
        }
    }

    private static bool Positive(double value) => double.IsFinite(value) && value > 0;
    private static bool NonNegative(double value) => double.IsFinite(value) && value >= 0;
}
