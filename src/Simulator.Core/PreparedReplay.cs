namespace Simulator.Core;

public sealed class PreparedReplay
{
    public const long MinuteMs = 60_000;
    private readonly Candle[] trade;
    private readonly Candle[] mark;
    private readonly Dictionary<long, double> funding = new();

    public PreparedReplay(IReadOnlyList<Candle> trade, IReadOnlyList<Candle> mark, long startMs, long endMs,
        long signalMs, InstrumentRules instrument, ReplayOptions options)
        : this(trade, mark, startMs, endMs, [signalMs], instrument, options) { }

    public PreparedReplay(IReadOnlyList<Candle> trade, IReadOnlyList<Candle> mark, long startMs, long endMs,
        IReadOnlyList<long> signals, InstrumentRules instrument, ReplayOptions options)
        : this(trade, mark, startMs, endMs, signals, instrument, options, null) { }

    public PreparedReplay(IReadOnlyList<Candle> trade, IReadOnlyList<Candle> mark, long startMs, long endMs,
        IReadOnlyList<long> signals, InstrumentRules instrument, ReplayOptions options,
        IReadOnlyDictionary<long, double>? funding)
    {
        ValidateOptions(instrument, options);
        if (startMs < 0 || startMs % MinuteMs != 0 || endMs % MinuteMs != 0 || endMs <= startMs)
            throw new ArgumentException("Начало и конец окна должны быть последовательными границами минут.");
        SignalTimes = signals.Distinct().Order().ToArray();
        if (SignalTimes.Any(time => time < startMs || time > endMs || time % MinuteMs != 0))
            throw new ArgumentException("Сигнал должен приходиться на границу минуты в окне прогона.", nameof(signals));
        if (trade.Count != (endMs - startMs) / MinuteMs || mark.Count != trade.Count)
            throw new ArgumentException("Ряды Trade и Mark должны полностью покрывать окно прогона.");

        this.trade = trade.ToArray();
        this.mark = mark.ToArray();
        for (var i = 0; i < this.trade.Length; i++)
        {
            var timestamp = startMs + i * MinuteMs;
            ValidateCandle(this.trade[i], timestamp, nameof(trade));
            ValidateCandle(this.mark[i], timestamp, nameof(mark));
        }

        if (funding is not null)
        {
            foreach (var (timestamp, rate) in funding)
            {
                if (!double.IsFinite(rate))
                    throw new ArgumentException($"Неконечная ставка funding на {timestamp}.", nameof(funding));
                if (timestamp >= startMs && timestamp < endMs && timestamp % MinuteMs == 0)
                    this.funding.Add(timestamp, rate);
            }
        }

        Instrument = instrument;
        Options = options;
    }

    internal ReadOnlySpan<Candle> Trade => trade;
    internal ReadOnlySpan<Candle> Mark => mark;
    private long[] SignalTimes { get; }
    internal ReadOnlySpan<long> Signals => SignalTimes;
    public InstrumentRules Instrument { get; }
    internal ReplayOptions Options { get; }
    internal bool TryFunding(long timestamp, out double rate) => funding.TryGetValue(timestamp, out rate);

    private static void ValidateOptions(InstrumentRules instrument, ReplayOptions options)
    {
        if (options.Calculation != "Full Candle" || options.Side is not ("LONG" or "SHORT") || options.Exit != "fixed"
            || !options.NextOpen || options.FirstOrderOffset != 0 || options.Stop is not null)
            throw new NotSupportedException("Поддерживается рыночный LONG или SHORT на следующем открытии с фиксированным тейком в Full Candle.");

        if (instrument.PriceTick <= 0 || instrument.PriceTick.Scale > 15 || !Positive(instrument.QuantityStep)
            || !NonNegative(instrument.MinimumQuantity) || !NonNegative(instrument.MinimumNotional))
            throw new ArgumentException("Некорректные шаги или биржевые минимумы.", nameof(instrument));
        if (!double.IsFinite(options.Slippage) || !double.IsFinite(options.Reinvest) || options.Reinvest is < 0 or > 1)
            throw new ArgumentException("Некорректное проскальзывание или доля реинвестирования.", nameof(options));
        if (!Positive(options.Budget) || !Positive(options.Leverage) || !Positive(options.Budget * options.Leverage)
            || !NonNegative(options.MakerFee) || !NonNegative(options.TakerFee) || !NonNegative(options.TakeProfit))
            throw new ArgumentException("Некорректный бюджет, плечо, комиссия или тейк.", nameof(options));
    }

    private static void ValidateCandle(Candle candle, long expectedTimestamp, string series)
    {
        if (candle.StartMs != expectedTimestamp)
            throw new ArgumentException($"Ожидалась свеча с началом {expectedTimestamp}.", series);

        if (!Positive(candle.Low) || !double.IsFinite(candle.High)
            || !(candle.Low <= candle.Open && candle.Open <= candle.High
                && candle.Low <= candle.Close && candle.Close <= candle.High))
            throw new ArgumentException($"Недопустимые цены свечи {expectedTimestamp}.", series);
    }

    private static bool Positive(double value) => double.IsFinite(value) && value > 0;
    private static bool NonNegative(double value) => double.IsFinite(value) && value >= 0;
}
