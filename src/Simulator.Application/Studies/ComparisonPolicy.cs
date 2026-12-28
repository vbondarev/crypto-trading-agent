using System.Text.Json;

namespace Simulator.Application.Studies;

using Research = Simulator.Contracts.Studies.Research;

internal sealed class ComparisonPolicy
{
    public int MinHistory { get; set; }
    public int MinGroups { get; set; }
    public decimal Coverage { get; set; }
    public decimal Effect { get; set; }
    public string Evidence { get; set; } = "";
    public int RegimeBars { get; set; } = 100;
    public int MarketBars { get; set; } = 100;
    public Funding[] Schedule { get; set; } = [];

    internal sealed record Funding(string Symbol, long From, long Until, int Minutes, long Known, string Source);
    internal bool Complete => MinHistory > 0 && MinGroups >= 2 && Coverage is > 0 and <= 1 &&
        Effect is > 0 and <= 1 && !string.IsNullOrWhiteSpace(Evidence);

    internal static long[] Cuts(long start, long end) =>
        Enumerable.Range(0, 6).Select(i => start + (long)Math.Ceiling((end - start) * (decimal)i / 5)).ToArray();

    internal static Research Pin(Research run, StructureOptions options, DateTimeOffset now)
    {
        if (run.Comparison != null || run.DataVersion == null)
        {
            return run;
        }
        var card = new
        {
            id = run.Id, run.DataVersion, run.ApiVersion, run.InstructionVersion, run.MethodologyVersion,
            run.Conditions.Symbol, run.Conditions.Start, run.Conditions.End,
            rules = "S03-8.1", request = "technical", options.Fingerprint, options.Comparison,
            origin = options.Window, atrLength = options.Period, atrFactor = options.Multiplier,
            families = new[] { "pivot", "structure-atr", "zone", "volume", "ema", "rsi", "atr", "turn" },
            indicators = new { ema = new[] { 20, 50 }, rsi = 14, atr = 14, volume = 20 },
            issuedBeforePin = run.Session != null || run.ContextRead || run.MarketDigest != null || run.Sequence > 0,
            cuts = Cuts(run.Conditions.Start.ToUnixTimeMilliseconds(), run.Conditions.End.ToUnixTimeMilliseconds()),
            scales = options.Scales, options.Horizons, options.Depths, options.BounceDistances, options.Continuations,
            pivotSizes = new[] { 3, 5, 7 }, filters = new[] { 0.5m, 1, 1.5m, 2 }, turns = options.Reversals,
            widthsPercent = options.PercentZones, widthsAtr = options.AtrZones,
            protocol = "§3.1–3.5, §4.1 · все предписанные пары один раз, общий полный H, пропуски отдельно. " +
                "Восстановление, реакция от точной цены, дополнительный ход. Время решения — старт, для касания до свечи. " +
                "Частоты контекста и расширения, логит ATR. Брайер по группам, минимум трёх блоков, равные места, " +
                "смежные точки с положительным знаком и поздним эффектом. Проверка значимости, интервалы и повторные " +
                "выборки неприменимы до этапа 9.",
        };
        return run with
        {
            Comparison = new(now, JsonSerializer.Serialize(card, ResearchProtocol.Json), options.Fingerprint,
                run.DataVersion, run.Session != null || run.ContextRead || run.MarketDigest != null || run.Sequence > 0),
        };
    }

    internal static string? Restriction(Research run, StructureOptions options) =>
        run.Comparison switch
        {
            null => "Нет предварительной карточки",
            { Exposed: true } => "Данные уже раскрывались",
            var c when c.Revision != run.DataVersion || c.Configuration != options.Fingerprint =>
                "Условия изменены после фиксации",
            _ when !options.Comparison.Complete => "Нет обоснованных минимумов покрытия и эффекта",
            _ => null,
        };
}
