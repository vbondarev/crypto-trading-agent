namespace Simulator.Core;

public sealed class PreparedReplay
{
    public const long MinuteMs = 60_000;
    private readonly Candle[] trade;
    private readonly Candle[] mark;

    public PreparedReplay(IReadOnlyList<Candle> trade, IReadOnlyList<Candle> mark, long startMs, long endMs,
        long signalMs, InstrumentRules instrument, ReplayOptions options)
    {
        ValidateOptions(instrument, options);
        if (startMs < 0 || startMs % MinuteMs != 0 || endMs % MinuteMs != 0 || endMs <= startMs)
            throw new ArgumentException("Начало и конец окна должны быть последовательными границами минут.");
        if (signalMs < startMs || signalMs > endMs || signalMs % MinuteMs != 0)
            throw new ArgumentException("Сигнал должен приходиться на границу минуты в окне прогона.", nameof(signalMs));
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

        SignalMs = signalMs;
        Instrument = instrument;
        Options = options;
    }

    internal ReadOnlySpan<Candle> Trade => trade;
    internal ReadOnlySpan<Candle> Mark => mark;
    internal long SignalMs { get; }
    public InstrumentRules Instrument { get; }
    internal ReplayOptions Options { get; }

    private static void ValidateOptions(InstrumentRules instrument, ReplayOptions options)
    {
        if (options.Calculation != "Full Candle" || options.Side != "LONG" || options.Exit != "fixed"
            || !options.NextOpen || options.FirstOrderOffset != 0 || options.Stop is not null
            || options.Reinvest != 0 || options.Slippage != 0)
            throw new NotSupportedException("S01 поддерживает один рыночный LONG на следующем открытии с фиксированным тейком в Full Candle.");

        if (instrument.PriceTick <= 0 || instrument.PriceTick.Scale > 15 || !Positive(instrument.QuantityStep)
            || !NonNegative(instrument.MinimumQuantity) || !NonNegative(instrument.MinimumNotional))
            throw new ArgumentException("Некорректные шаги или биржевые минимумы.", nameof(instrument));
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
