using System.Globalization;
using static Simulator.Application.Studies.MarketAnalysis;

namespace Simulator.Application.Studies;

internal static class MarketInterpretation
{
    internal static string Verdict(Cell cell) => cell.Count == 0 ? "empty"
        : cell.Analogs.Limit != null ? "limited"
        : cell.Analogs.Hypothesis switch { "рост" => "up", "снижение" => "down", _ => "mixed" };

    internal static Report? Apply(Report report, IReadOnlyDictionary<string, string> choices)
    {
        if (choices.Count != report.Horizons.Sum(h => h.Cells.Length))
        {
            return null;
        }
        var horizons = new List<Horizon>();
        foreach (var h in report.Horizons)
        {
            var cells = new List<Cell>();
            foreach (var cell in h.Cells)
            {
                if (!choices.TryGetValue(cell.Key, out var verdict) || verdict != Verdict(cell))
                {
                    return null;
                }
                var symbol = report.Conditions.Symbol;
                var text = verdict == "empty" ? "В этот период такое сочетание не наблюдалось. О движении монеты судить нельзя."
                    : $"{symbol} за те же {h.Hours} ч. Медиана по первым наблюдениям эпизодов — {Format(cell.Median)}. " +
                      $"Средняя половина значений лежит между {Format(cell.Q1)} и {Format(cell.Q3)}. " +
                      "Это одновременное изменение, оно не предсказывает следующий интервал.";
                if (verdict == "mixed")
                {
                    text += " В прошлых случаях ни рост, ни снижение не достигли порога для гипотезы.";
                }
                cells.Add(cell with { Explanation = text });
            }
            horizons.Add(h with { Cells = cells.ToArray() });
        }
        return report with { Horizons = horizons.ToArray() };
    }

    private static string Format(decimal? number) => number!.Value.ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture) + " %";
}
