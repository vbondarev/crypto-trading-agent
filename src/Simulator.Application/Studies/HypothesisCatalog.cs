using static Simulator.Application.Studies.Comparisons;

namespace Simulator.Application.Studies;

internal static class HypothesisCatalog
{
    internal const string Version = "S03-9.1";
    internal const string Rsi = "Дополнительный RSI";
    internal const string Interaction = "Взаимодействие";
    internal const string Timing = "Подтверждение";
    internal const string Activity = "Актуальность";
    internal static readonly string[] RsiRules = ["Скорость", "Длительность", "Дивергенция", "Выход"];
    internal static readonly string[] Products = ["D1/H4 × BTC/ETH", "Событие × рынок", "Объём × превышение",
        "EMA × тренд", "Глубина × волатильность", "RSI × подтверждение"];
    internal static readonly string[] Signals = ["Выход → одно закрытие", "Выход → два закрытия", "Одно → два закрытия"];
    internal static readonly string[] Filters = ["Срок", "Серия", "Контроль"];
    internal sealed record Test(Slice Slice, string Family, string Variant)
    {
        public bool Classification => Family is Timing or Activity;
    }

    // Варианты перечисляются даже если на срезе нет ни одного наблюдения.
    internal static IEnumerable<Test> Enumerate(string symbol, StructureOptions options)
    {
        var markets = new[] { "" }.AsEnumerable();
        foreach (var instrument in new[] { "BTCUSDT", "ETHUSDT" }.Where(s => s != symbol))
        {
            markets = markets.SelectMany(p => new[] { -1, 0, 1 }.Select(x =>
                (p.Length == 0 ? "" : p + "/") + instrument + "=" + x));
        }
        var regimes = markets.Append("?").ToArray();
        var axes = from scale in options.Scales from h in options.Horizons from up in new[] { false, true } select (scale, h, up);
        foreach (var (scale, h, up) in axes)
        {
            foreach (var (kind, parameters) in new[] { ("depth", options.Depths), ("exit", options.Continuations), ("bounce", options.BounceDistances) })
            {
                foreach (var parameter in parameters)
                {
                    var pooled = new Slice(scale, kind, up, h, parameter, "*");
                    foreach (var market in regimes)
                    {
                        var scope = pooled with { Market = market };
                        foreach (var (family, variant) in Variants(options, scale, kind))
                        {
                            yield return new(scope, family, variant);
                        }
                        if (kind == "exit")
                        {
                            yield return new(scope, Interaction, Products[2]);
                            yield return new(scope, Interaction, Products[3]);
                        }
                        if (kind == "depth")
                        {
                            yield return new(scope, Interaction, Products[5]);
                        }
                    }
                    if (kind == "exit")
                    {
                        yield return new(pooled, Interaction, Products[0]);
                        yield return new(pooled, Interaction, Products[1]);
                    }
                }
            }
            foreach (var market in regimes)
            {
                yield return new(new(scale, "depth", up, h, 0, market), Interaction, Products[4]);
            }
        }
    }

    private static IEnumerable<(string Family, string Variant)> Variants(StructureOptions options, string scale, string kind)
    {
        foreach (var w in new[] { 3, 5, 7 })
        {
            if (w != 5)
            {
                yield return ("Окно", w.ToString());
            }
            foreach (var value in new[] { "0.5", "1", "1.5", "2" })
            {
                yield return ("Фильтр " + w, value);
            }
        }
        foreach (var name in new[] { "EMA20", "EMA50", "Наклон 20", "Наклон 50", "Порядок EMA", "RSI",
            "Знак RSI", "Предыдущее изменение RSI", "ATR %", "Изменение ATR", "Режим ATR", "Объём" })
        {
            yield return (name, name);
        }
        if (kind == "exit")
        {
            yield return ("Объём до пробоя", "Объём до пробоя");
        }
        if (kind != "bounce")
        {
            yield return ("Шкала движения", "ATR");
        }
        else
        {
            foreach (var rule in options.PercentZones.Select((_, i) => "p" + i).Concat(options.AtrZones.Select((_, i) => "a" + i)))
            {
                yield return ("Зона", rule);
            }
            foreach (var method in Signals)
            {
                yield return (Timing, method);
            }
            foreach (var rule in Filters)
            {
                yield return (Activity, rule);
            }
        }
        if (scale is "H1" or "M15")
        {
            foreach (var value in options.Reversals)
            {
                yield return (Turn, FormattableString.Invariant($"{value}"));
            }
        }
        foreach (var rule in RsiRules)
        {
            yield return (Rsi, rule);
        }
    }
}
