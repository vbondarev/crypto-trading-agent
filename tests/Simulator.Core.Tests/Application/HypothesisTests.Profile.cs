using System.Text.Json;
using Simulator.Application.Storage.CandleHistory;
using Simulator.Application.Studies;
using Simulator.Contracts.Studies;
using Xunit;
using static Simulator.Application.Studies.HypothesisCatalog;

namespace Simulator.Core.Tests.Application;

public sealed partial class HypothesisTests
{
    private const long Day = 86400000L;
    private const int PartDays = 144;
    private const long Until = 5 * PartDays * Day;
    private const string Symbol = "BTCUSDT";

    private static Research ArtificialStudy()
    {
        var date = DateTimeOffset.UnixEpoch;
        var form = new Conditions(Symbol, "LONG", date, date.AddMilliseconds(Until), 50, 500, 5, 50, 10, 10, 20);
        return new Research("fixture-257", form, "artificial", 0) { DataVersion = "synthetic-257" };
    }

    private static StructureOptions SyntheticSettings(Research run)
    {
        var options = Profile();
        options.Scales = ["D1"];
        options.Period = 1;
        // Не связываем первое касание с восстановлением от единственной
        // опоры начального участка. В этом примере ход не превышает 9%.
        options.Depths = [10];
        options.Comparison = new()
        {
            Coverage = 1, MinHistory = 3, MinGroups = 12, Effect = 0.01m,
            Evidence = "Полная тройка в каждом малом блоке и четыре тройки в каждом участке.",
        };
        // Отдельный расчёт m для BTC. Три целевых семейства, четыре режима ETH
        // (включая неизвестный), два направления, две общие проверки и три доли.
        const int m = 2 * (4 * (33 + 34 + 38 + 3) + 2);
        options.Inference = new()
        {
            BlockMilliseconds = 72 * Day, MinBlocks = 4, Repeats = 4000 * m, Budget = 3L * 2 * 4000 * m * (4 + 8 + 16),
            MaxWidth = 0.7m, Tolerance = 0.05m, LossLimit = 0.2m, DependenceVerified = true,
            Origin = "Искусственные свечи, две последовательности с известными исходами. Запрещён перенос на рынок.",
            Evidence = "H=4, включая слежение за сигналом до 8 дней. Минимальный блок 36 дней включает три отдельных касания. " +
                "Счётчики допуска — тестовые входы, не результаты калибровки.",
            CompleteReports = 110, CoveredReports = 110, FalseReports = 0,
        };
        options.Inference.Profile = InferenceOptions.ProfileKey(run, options, m);
        return options;
    }

    [Fact]
    public void QualificationOnlyAppliesToTheCalibratedConfiguration()
    {
        var run = ArtificialStudy();
        var original = SyntheticSettings(run);
        var m = Enumerate(Symbol, original).Sum(t => t.Family == Activity ? 2 : 1);
        var key = original.Inference.Profile;
        Assert.Equal(key, InferenceOptions.ProfileKey(run, original, m));
        Assert.NotEqual(key, InferenceOptions.ProfileKey(run with { DataVersion = "other" }, original, m));
        Assert.NotEqual(key, InferenceOptions.ProfileKey(run, original, m + 1));
        Action<StructureOptions>[] changes =
        [
            s => s.Horizons = [12], s => s.Depths = [2], s => s.Comparison.Effect = 0.02m,
            s => s.Comparison.Coverage = 0.75m, s => s.Comparison.MinGroups++, s => s.Inference.Seed++,
            s => s.Inference.ControlDistance *= 2, s => s.Inference.CoveredReports--, s => s.Inference.Origin = "unknown",
        ];
        foreach (var change in changes)
        {
            var options = SyntheticSettings(run);
            change(options);
            Assert.Equal(m, Enumerate(Symbol, options).Sum(t => t.Family == Activity ? 2 : 1));
            Assert.NotEqual(key, InferenceOptions.ProfileKey(run, options, m));
            Assert.Equal(key, options.Inference.Profile);
        }
    }

    // Дни 0–143 задают единственный минимум 100. Далее по одному касанию
    // каждые 12 дней. A — выход с ложным сигналом без закрытий и реакции.
    // Б — одно своевременное закрытие, цель на следующей свече, второе поздно.
    private static Minute ArtificialDay(int day)
    {
        var part = day / PartDays;
        var approach = day / 12 % 3;
        var a = approach < (part % 2 == 1 ? 1 : 2);
        var step = day % 12;
        var (open, high, low, close) = (105, 109, 105, 105);
        if (day == 3)
        {
            low = 100;
        }
        else if (part > 0 && step is >= 2 and <= 6)
        {
            if (a)
            {
                (open, high, low, close) = (100, 101, 100, 100);
            }
            else if (step == 2)
            {
                (open, high, low, close) = (100, 101, 100, 101);
            }
            else if (step == 3)
            {
                (open, high, low, close) = (101, 109, 100, 105);
            }
        }
        return new(Symbol, day * Day, (day + 1) * Day, (day + 1) * Day, open, high, low, close, 10, "synthetic");
    }

    [Fact]
    public async Task PinnedCandlesProduceFourOutcomesAndRejectUnqualifiedProfiles()
    {
        var token = TestContext.Current.CancellationToken;
        var original = ArtificialStudy();
        var options = SyntheticSettings(original);
        var run = ComparisonPolicy.Pin(original, options, DateTimeOffset.UnixEpoch);
        var bars = new List<PriceStructure.Bar>();
        var raw = Enumerable.Range(0, PartDays * 5).Select(ArtificialDay).ToArray();
        var scale = PriceStructure.Calculate("D1", raw, 0, Until, options, 0, token, bars.Add);
        var market = ComparisonFeatures.Market(bars.Select(b => b with { Close = 250 }), options.Comparison.MarketBars);
        var inputs = new Dictionary<string, Comparisons.Input> { ["D1"] = new(bars, new() { ["ETHUSDT"] = market }) };
        var news = new NewsAnalysis.Report(0, Until, [], [], "synthetic");
        async Task<(HypothesisReport.Result Report, Comparisons.Study Study)> Evaluate(Research pinned, StructureOptions settings)
        {
            var structure = new PriceStructure.Report(pinned.Id, Symbol, pinned.DataVersion!, "fixture", settings.Fingerprint,
                0, Until, [scale], PriceStructure.Group(scale.Legs));
            var events = await Outcomes.Analyze(structure, news, settings, _ => Task.CompletedTask, token);
            var study = Comparisons.Analyze(pinned, structure, events, settings, inputs, token);
            var digest = ResearchProtocol.Hash(JsonSerializer.Serialize(study, ResearchProtocol.Json));
            var result = HypothesisReport.Evaluate(pinned with { TechnicalDigest = digest }, study, structure, events, news, settings, token);
            return (result, study);
        }
        var (report, study) = await Evaluate(run, options);
        var catalog = Enumerate(Symbol, options).ToArray();
        Assert.Empty(report.Limits);
        Assert.Equal(catalog.Length, report.Count);
        Assert.Equal(868, report.M);
        var contrasts = catalog.Select((test, id) => (test, id))
            .Where(x => x.test.Family == Timing && x.test.Slice is { Up: true, Market: "ETHUSDT=0" })
            .Select(x => report.Cards[x.id]).ToArray();
        Assert.Equal(3, contrasts.Length);
        Assert.All(contrasts, c =>
        {
            Assert.Equal(48, c.Total);
            Assert.Empty(c.Excluded);
            Assert.Equal(48, c.Matched);
            Assert.Equal(48, c.Groups);
            Assert.Equal([8, 16, 4], c.Intervals.Select(i => i.Count));
        });
        Assert.Equal([0.5m, 0m, -0.5m], contrasts.Select(c => c.Gain!.Value));
        Assert.Equal([0, 1, 2], contrasts.Select(c => c.Outcome));
        // На основной сетке четыре блока каждого типа. У крайних точек
        // вероятность 1/256, больше хвоста 0,025/868. Эталон выводится
        // из числа A и Б в тройке, без чтения оценок приложения.
        var bounds = new[] { (1m / 3, 2m / 3), (-1m / 3, 1m / 3), (-2m / 3, -1m / 3) };
        for (var i = 0; i < contrasts.Length; i++)
        {
            var effect = contrasts[i].Intervals[0].Effect!;
            Assert.Equal(bounds[i].Item1, effect.Low, 9);
            Assert.Equal(bounds[i].Item2, effect.High, 9);
        }
        Assert.Equal([1, 1, 1, 841], report.Counts);
        Assert.Equal(report.Count, report.Counts.Sum());
        if (Environment.GetEnvironmentVariable("EXPORT_SYNTHETIC_HYPOTHESES") == "1")
        {
            var data = new { report, study.Anchors, run.Conditions.Symbol, run.Conditions.Side };
            await File.WriteAllTextAsync(Path.Combine(AppContext.BaseDirectory, "hypotheses-example.json"),
                JsonSerializer.Serialize(data, ResearchProtocol.Json), token);
        }

        // Для меньшей глубины ранний прогноз доступен до конца первой части,
        // но полный путь восстановления связывает опору с первым касанием.
        var bridge = SyntheticSettings(original);
        bridge.Depths = [1];
        bridge.Inference.Profile = InferenceOptions.ProfileKey(original, bridge, report.M);
        var (connected, connectedStudy) = await Evaluate(ComparisonPolicy.Pin(original, bridge, DateTimeOffset.UnixEpoch), bridge);
        Assert.Empty(connected.Limits);
        Assert.Equal(report.M, connected.M);
        foreach (var contrast in contrasts)
        {
            var reduced = connected.Cards[contrast.Id];
            Assert.Equal(48, reduced.Total);
            Assert.Equal(47, reduced.Matched);
            Assert.Equal(1, reduced.Excluded["Поздняя связь с обучением"]);
            Assert.Equal(3, reduced.Outcome);
            Assert.Empty(reduced.Intervals);
            // Изменился ID из-за добавленной цели глубины. Сравниваем по времени.
            Assert.Equal(contrast.Pairs.Skip(1).Select(p => (study.Anchors[p.Id].Time, p.Baseline, p.Variant)),
                reduced.Pairs.Select(p => (connectedStudy.Anchors[p.Id].Time, p.Baseline, p.Variant)));
        }

        // Невалидные классы должны давать только четвёртый исход со всеми карточками.
        foreach (var change in new[] { "устаревший профиль", "покрытие", "разрыв", "зависимость" })
        {
            var settings = SyntheticSettings(original);
            var p = settings.Inference;
            switch (change)
            {
                case "устаревший профиль":
                    settings.Comparison.Effect = 0.02m;
                    break;
                case "покрытие":
                    p.CoveredReports = 106; // AC17, π=0,5 и m=1, 106/110 дают нижнюю границу 0,918721.
                    break;
                case "разрыв":
                    p.StructuralBreak = true;
                    break;
                default:
                    p.DependenceVerified = false;
                    break;
            }
            if (change != "устаревший профиль")
            {
                p.Profile = InferenceOptions.ProfileKey(original, settings, report.M);
            }
            var pinned = ComparisonPolicy.Pin(original, settings, DateTimeOffset.UnixEpoch);
            var (limited, _) = await Evaluate(pinned, settings);
            var reason = Assert.Single(limited.Limits);
            Assert.Contains(change is "разрыв" or "зависимость" ? "разрыв" : "калибровки", reason);
            Assert.Equal(report.Count, limited.Counts[3]);
            Assert.All(limited.Cards.Values, c => Assert.Empty(c.Intervals));
        }
    }
}
