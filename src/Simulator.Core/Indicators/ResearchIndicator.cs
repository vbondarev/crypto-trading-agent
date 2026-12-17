using System.Collections.ObjectModel;
using Simulator.Core.History;
using Simulator.Core.Replay;

namespace Simulator.Core.Indicators;

/// <summary>A named, immutable set of parameters for a closed research indicator.</summary>
public sealed class ResearchIndicator : IEquatable<ResearchIndicator>
{
    private readonly double?[] values;

    private ResearchIndicator(string name, double?[] values)
    {
        Name = name;
        this.values = values;
    }

    public string Name { get; }

    public static IReadOnlyList<string> Names => ResearchIndicators.Names;

    public IReadOnlyDictionary<string, double?> Parameters => new ReadOnlyDictionary<string, double?>(
        ResearchIndicators.GetDefinition(Name).Parameters.Select((parameter, index) => (parameter.Name, Value: values[index]))
            .ToDictionary(parameter => parameter.Name, parameter => parameter.Value, StringComparer.Ordinal));

    public static ResearchIndicator Create(string name, IReadOnlyDictionary<string, object?>? parameters = null)
    {
        ArgumentNullException.ThrowIfNull(name);
        var definition = ResearchIndicators.GetDefinition(name);
        if (parameters is not null)
        {
            foreach (var key in parameters.Keys)
            {
                if (definition.IndexOf(key) < 0)
                {
                    throw new ArgumentException($"Unknown {name} parameter: {key}", nameof(parameters));
                }
            }
        }

        var values = new double?[definition.Parameters.Length];
        for (var i = 0; i < values.Length; i++)
        {
            var parameter = definition.Parameters[i];
            var supplied = parameters is not null && parameters.TryGetValue(parameter.Name, out var value)
                ? value : parameter.Default;
            values[i] = Validate(name, parameter.Name, supplied);
        }

        return new(name, values);
    }

    public bool Equals(ResearchIndicator? other) =>
        other is not null && Name == other.Name && values.AsSpan().SequenceEqual(other.values);

    public override bool Equals(object? obj) => obj is ResearchIndicator other && Equals(other);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Name, StringComparer.Ordinal);
        foreach (var value in values)
        {
            hash.Add(value);
        }

        return hash.ToHashCode();
    }

    internal double? Value(string parameter) => values[ResearchIndicators.GetDefinition(Name).IndexOf(parameter)];
    internal int Length(string parameter) => (int)Value(parameter)!.Value;
    internal double Number(string parameter) => Value(parameter)!.Value;

    private static double? Validate(string name, string parameter, object? input)
    {
        const string Alma = "Arnaud Legoux Moving Average";
        const string LeastSquares = "Least Squares Moving Average";

        if (parameter == "atr_period" && input is null)
        {
            return null;
        }

        var number = input switch { int integer => integer, double real => real, _ => double.NaN };
        var valid = parameter switch
        {
            "offset" when name == Alma => number is >= 0 and <= 1,
            "offset" => input is int and >= 0,
            "k" or "sigma" or "inner_amp" => number > 0 && double.IsFinite(number),
            IndicatorKey.Period when name == LeastSquares => input is int and >= 2,
            _ => input is int and > 0,
        };
        return valid ? number : throw new ArgumentException($"Invalid {name} parameter: {parameter}", "parameters");
    }
}

internal static partial class ResearchIndicators
{
    internal sealed record Definition(Func<Input, ResearchIndicator, double?[]> Calculate,
        (string Name, object? Default)[] Parameters)
    {
        internal int IndexOf(string name) => Array.FindIndex(Parameters, parameter => parameter.Name == name);
    }

    internal sealed class Input(IReadOnlyList<HistoryBar> bars, int intervalMinutes)
    {
        internal IReadOnlyList<HistoryBar> Bars { get; } = bars;
        internal int IntervalMinutes { get; } = intervalMinutes;
        internal double[] Close => field ??= Bars.Select(bar => bar.Prices.Close).ToArray();
        internal double?[] Closes => field ??= Close.Select(value => (double?)value).ToArray();
    }

    private static readonly Dictionary<string, Definition> Definitions = BuildCatalog();
    internal static ReadOnlyCollection<string> Names { get; } = Array.AsReadOnly(Definitions.Keys.Order(StringComparer.Ordinal).ToArray());

    internal static Definition GetDefinition(string name) => Definitions.TryGetValue(name, out var definition)
        ? definition : throw new ArgumentException($"Unsupported indicator: {name}", nameof(name));

    internal static double?[] Calculate(ResearchIndicator indicator, IReadOnlyList<HistoryBar> bars, int intervalMinutes) =>
        GetDefinition(indicator.Name).Calculate(new(bars, intervalMinutes), indicator);

    private static Dictionary<string, Definition> BuildCatalog()
    {
        var catalog = new Dictionary<string, Definition>(StringComparer.Ordinal);
        void Add(string name, Func<Input, ResearchIndicator, double?[]> calculate,
            params (string Name, object? Default)[] parameters) => catalog.Add(name, new(calculate, parameters));

        Add("Average True Range", (s, p) => Atr(s.Bars, p.Length(IndicatorKey.Period), false), (IndicatorKey.Period, 14));
        Add("Average True Range (%)", (s, p) => Atr(s.Bars, p.Length(IndicatorKey.Period), true), (IndicatorKey.Period, 14));
        Add("SuperTrend", (s, p) => SuperTrend(s.Bars, p.Length(IndicatorKey.Period), p.Number("k")), (IndicatorKey.Period, 10), ("k", 3));
        Add("Average Directional Index", (s, p) => Adx(s.Bars, p.Length(IndicatorKey.Period), p.Length("smoothing")),
            (IndicatorKey.Period, 14), ("smoothing", 14));
        Add("Vortex (+)", (s, p) => Vortex(s.Bars, p.Length(IndicatorKey.Period), true), (IndicatorKey.Period, 14));
        Add("Vortex (-)", (s, p) => Vortex(s.Bars, p.Length(IndicatorKey.Period), false), (IndicatorKey.Period, 14));
        Add("Simple Moving Average", (s, p) => Rolling(s.Closes, p.Length(IndicatorKey.Period), Mean), (IndicatorKey.Period, 9));
        Add("Weighted Moving Average", (s, p) => Wma(s.Closes, p.Length(IndicatorKey.Period)), (IndicatorKey.Period, 9));
        Add("Smoothed Moving Average", (s, p) => Wilder(s.Closes, p.Length(IndicatorKey.Period)), (IndicatorKey.Period, 7));
        Add("Hull Moving Average", (s, p) => Hull(s.Closes, p.Length(IndicatorKey.Period)), (IndicatorKey.Period, 9));
        Add("Hull Volume Moving Average", (s, p) => Hull(Volumes(s.Bars), p.Length(IndicatorKey.Period)), (IndicatorKey.Period, 9));
        Add("Volume Weighted Moving Average", (s, p) => Vwma(s.Bars, s.Close, p.Length(IndicatorKey.Period)), (IndicatorKey.Period, 20));
        Add("Arnaud Legoux Moving Average", (s, p) => Alma(s.Closes, p.Length(IndicatorKey.Period), p.Number("offset"), p.Number("sigma")),
            (IndicatorKey.Period, 9), ("offset", 0.85), ("sigma", 6));
        Add("Least Squares Moving Average", (s, p) => Lsma(s.Closes, p.Length(IndicatorKey.Period), p.Length("offset")),
            (IndicatorKey.Period, 25), ("offset", 0));
        Add("Ichimoku Conversion Line", (s, p) => Donchian(s.Bars, p.Length(IndicatorKey.Period), Band.Middle), (IndicatorKey.Period, 9));
        Add("Ichimoku Base Line", (s, p) => Donchian(s.Bars, p.Length(IndicatorKey.Period), Band.Middle), (IndicatorKey.Period, 26));
        Add("Commodity Channel Index", (s, p) => Cci(s.Bars, p.Length(IndicatorKey.Period)), (IndicatorKey.Period, 20));
        Add("Chande Momentum Oscillator", (s, p) => Cmo(s.Close, p.Length(IndicatorKey.Period)), (IndicatorKey.Period, 9));
        Add("Williams %R", (s, p) => Williams(s.Bars, s.Closes, p.Length(IndicatorKey.Period)), (IndicatorKey.Period, 14));
        Add("Awesome Oscillator", (s, _) => Awesome(s.Bars));
        Add("Balance of Power", (s, _) => s.Bars.Select(bar =>
        {
            var b = bar.Prices;
            return (double?)(b.High > b.Low ? (b.Close - b.Open) / (b.High - b.Low) : 0);
        }).ToArray());
        Add("Chaikin Oscillator", (s, p) => Chaikin(s.Bars, p.Length("fast"), p.Length("slow")), ("fast", 3), ("slow", 10));
        Add("MACD", (s, p) => Macd(s.Close, p.Length("fast"), p.Length("slow")), ("fast", 12), ("slow", 26));
        Add("MACD (Signal)", (s, p) => MacdSignal(s.Close, p.Length("fast"), p.Length("slow"), p.Length(IndicatorKey.Period)),
            ("fast", 12), ("slow", 26), (IndicatorKey.Period, 9));
        Add("Stochastic (%K)", (s, p) => Stochastic(s.Bars, s.Closes, p.Length(IndicatorKey.Period), p.Length(IndicatorKey.SmoothK), null),
            (IndicatorKey.Period, 14), (IndicatorKey.SmoothK, 1));
        Add("Stochastic (%D)", (s, p) => Stochastic(s.Bars, s.Closes, p.Length(IndicatorKey.Period), p.Length(IndicatorKey.SmoothK), p.Length(IndicatorKey.SmoothD)),
            (IndicatorKey.Period, 14), (IndicatorKey.SmoothK, 1), (IndicatorKey.SmoothD, 3));
        Add("Stochastic RSI (%K)", (s, p) => StochasticRsi(s.Close, p.Length("rsi_period"), p.Length("stoch_period"), p.Length(IndicatorKey.SmoothK), null),
            ("rsi_period", 14), ("stoch_period", 14), (IndicatorKey.SmoothK, 3));
        Add("Stochastic RSI (%D)", (s, p) => StochasticRsi(s.Close, p.Length("rsi_period"), p.Length("stoch_period"), p.Length(IndicatorKey.SmoothK), p.Length(IndicatorKey.SmoothD)),
            ("rsi_period", 14), ("stoch_period", 14), (IndicatorKey.SmoothK, 3), (IndicatorKey.SmoothD, 3));
        Add("Rate of Change", (s, p) => RateOfChange(s.Close, p.Length(IndicatorKey.Period)), (IndicatorKey.Period, 9));
        Add("Price Change (% Open to Close)", (s, _) => s.Bars.Select(bar => (double?)(100 * (bar.Prices.Close / bar.Prices.Open - 1))).ToArray());
        Add("Nominal Volume", (s, _) => s.Bars.Select(bar => (double?)bar.Turnover).ToArray());
        Add("Volume Ratio (SMA)", (s, p) => VolumeRatio(s.Bars, p.Length(IndicatorKey.Period), false, false), (IndicatorKey.Period, 21));
        Add("Volume Ratio (Previous SMA)", (s, p) => VolumeRatio(s.Bars, p.Length(IndicatorKey.Period), true, false), (IndicatorKey.Period, 21));
        Add("Relative Volume (Previous Median)", (s, p) => VolumeRatio(s.Bars, p.Length(IndicatorKey.Period), true, true), (IndicatorKey.Period, 20));
        Add("Volume Spike Detector", (s, p) => VolumeRatio(s.Bars, p.Length(IndicatorKey.Period), false, false), (IndicatorKey.Period, 21));
        Add("Connors RSI", (s, p) => ConnorsRsi(s.Close, p.Length("rsi_length"), p.Length("up_down_length"), p.Length("roc_length")),
            ("rsi_length", 3), ("up_down_length", 2), ("roc_length", 100));
        Add("Relative Volatility Index", (s, p) => RelativeVolatility(s.Close, s.Closes, p.Length(IndicatorKey.Period)), (IndicatorKey.Period, 10));
        Add("Ehlers SuperSmoother", (s, p) => SuperSmoother(s.Close, p.Length(IndicatorKey.Period)).Select(value => (double?)value).ToArray(),
            (IndicatorKey.Period, 10));
        Add("Ichimoku Leading Span A", (s, p) => IchimokuSpanA(s.Bars, p.Length("conversion_period"), p.Length("base_period")),
            ("conversion_period", 9), ("base_period", 26));
        Add("Ichimoku Leading Span B", (s, p) => Delay(Donchian(s.Bars, p.Length(IndicatorKey.Period), Band.Middle), 26), (IndicatorKey.Period, 52));
        Add("Ichimoku Lagging Span", (s, p) => Delay(s.Closes, p.Length("lag_shift")), ("lag_shift", 26));
        Add("Day of the Month", (s, _) => Calendar(s, date => date.Day));
        Add("Day of the Week", (s, _) => Calendar(s, date => date.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)date.DayOfWeek));
        Add("Hour of the Day", (s, _) => Calendar(s, date => date.Hour));

        foreach (var band in new[] { Band.Lower, Band.Middle, Band.Upper })
        {
            Add($"Bollinger Bands ({band})", (s, p) => Bollinger(s.Closes, p.Length(IndicatorKey.Period), p.Number("k"), band),
                (IndicatorKey.Period, 20), ("k", 2));
            Add($"Donchian Channel ({band})", (s, p) => Donchian(s.Bars, p.Length(IndicatorKey.Period), band), (IndicatorKey.Period, 20));
            Add($"Keltner Channel ({band})", (s, p) => Keltner(s, p.Length(IndicatorKey.Period), p.Number("k"), p.Value("atr_period"), band),
                (IndicatorKey.Period, 20), ("k", 2), ("atr_period", null));
            Add($"Mean Reversion Channel ({band})", (s, p) => MeanReversion(s.Bars, p.Length(IndicatorKey.Period), p.Number("k"), band),
                (IndicatorKey.Period, 200), ("k", 2.415));
            Add($"Turtle Zone ({band})", (s, p) => Turtle(s.Bars, p.Length(IndicatorKey.Period), p.Number("inner_amp"), band),
                (IndicatorKey.Period, 200), ("inner_amp", 5.6));
        }

        Add("Bollinger Bands (Width)", (s, p) => Bollinger(s.Closes, p.Length(IndicatorKey.Period), p.Number("k"), Band.Width),
            (IndicatorKey.Period, 20), ("k", 2));
        return catalog;
    }

    private static double?[] Calendar(Input input, Func<DateTimeOffset, int> value)
    {
        var width = PreparedReplay.MinuteMs * input.IntervalMinutes;
        return input.Bars.Select(bar =>
            (double?)value(DateTimeOffset.FromUnixTimeMilliseconds(bar.Prices.StartMs + width))).ToArray();
    }
}
