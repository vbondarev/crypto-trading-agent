using Simulator.Application.Studies;
using Xunit;
using static Simulator.Application.Studies.BlockInference;

namespace Simulator.Core.Tests.Application;

public sealed partial class HypothesisTests
{
    [Fact]
    public void WholeCatalogueMatchesIndependentOrderedManifest()
    {
        var baseline = new List<string>();
        foreach (var width in new[] { "3", "5", "7" })
        {
            if (width != "5")
            {
                baseline.Add("Окно:" + width);
            }
            baseline.AddRange(new[] { "0.5", "1", "1.5", "2" }.Select(p => $"Фильтр {width}:{p}"));
        }
        baseline.AddRange(new[] { "EMA20", "EMA50", "Наклон 20", "Наклон 50", "Порядок EMA", "RSI",
            "Знак RSI", "Предыдущее изменение RSI", "ATR %", "Изменение ATR", "Режим ATR", "Объём" }.Select(p => $"{p}:{p}"));
        string[] last = ["Разворот:0.5", "Разворот:1", "Разворот:2", "Разворот:3", "Разворот:5",
            "Дополнительный RSI:Скорость", "Дополнительный RSI:Длительность", "Дополнительный RSI:Дивергенция", "Дополнительный RSI:Выход"];
        var expected = new List<string>();
        foreach (var up in new[] { false, true })
        {
            void Add(string kind, string market, int parameter, params string[] tests) =>
                expected.AddRange(tests.Select(t => $"H1/{kind}/{up}/4/{parameter}/{market}/{t}"));
            string[] regimes = ["ETHUSDT=-1", "ETHUSDT=0", "ETHUSDT=1", "?"];
            foreach (var regime in regimes)
            {
                Add("depth", regime, 1, [.. baseline, "Шкала движения:ATR", .. last, "Взаимодействие:RSI × подтверждение"]);
            }
            foreach (var regime in regimes)
            {
                Add("exit", regime, 1, [.. baseline, "Объём до пробоя:Объём до пробоя", "Шкала движения:ATR", .. last,
                    "Взаимодействие:Объём × превышение", "Взаимодействие:EMA × тренд"]);
            }
            Add("exit", "*", 1, "Взаимодействие:D1/H4 × BTC/ETH", "Взаимодействие:Событие × рынок");
            foreach (var regime in regimes)
            {
                Add("bounce", regime, 1, [.. baseline, "Зона:p0", "Зона:a0", "Подтверждение:Выход → одно закрытие",
                    "Подтверждение:Выход → два закрытия", "Подтверждение:Одно → два закрытия",
                    "Актуальность:Срок", "Актуальность:Серия", "Актуальность:Контроль", .. last]);
            }
            foreach (var regime in regimes)
            {
                Add("depth", regime, 0, "Взаимодействие:Глубина × волатильность");
            }
        }
        var actual = HypothesisCatalog.Enumerate("BTCUSDT", Profile()).Select(t =>
            $"{t.Slice.Scale}/{t.Slice.Kind}/{t.Slice.Up}/{t.Slice.H}/{t.Slice.Parameter}/{t.Slice.Market}/{t.Family}:{t.Variant}");
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void CorrectionChangesTheConclusionAndUnstableTailsAreRejected()
    {
        // Отдельный эталон BigInt, старшие четыре бита SplitMix64 для 16 равновероятных блоков.
        // Средние индексы по позициям 100 и 19900 составили 4,5 и 10,4375.
        var settings = new InferenceOptions { Repeats = 20000, Seed = 257, Tolerance = 0.0001m, MinBlocks = 8,
            MaxWidth = 0.2m, Budget = 1000000 };
        var grid = Enumerable.Range(0, 16).Select(i => new Block(i, i + 1, [i])).ToArray();
        var values = Enumerable.Range(0, 16).ToDictionary(i => i, i => new Contribution(i / 100m, 0, 0));
        Estimate Run(int m) => Calculate(1, grid, values, settings, m, false, TestContext.Current.CancellationToken);
        var ordinary = Run(1);
        var adjusted = Run(5);
        Assert.Equal(new Interval(0.0525m, 0.0975m), ordinary.Effect);
        Assert.Equal(new Interval(0.045m, 0.104375m), adjusted.Effect);
        Assert.True(ordinary.Effect!.Low > 0.05m && adjusted.Effect!.Low < 0.05m);
        Assert.Equal(adjusted, Run(5));
        Assert.Equal(1, HypothesisReport.Decide([ordinary, ordinary, ordinary], [1, 1, 1, 1], 0.0525m, false, true));
        settings.Seed = 42;
        Assert.Equal("Нестабильные границы двух серий", Run(5).Reason);
        settings.Seed = 257;
        settings.MaxWidth = 0.01m;
        Assert.Equal("Слишком широкий интервал", Run(5).Reason);
    }
}
