using Simulator.Core.Replay;
using Simulator.Core.Signals;

namespace Simulator.Application.Studies;

internal sealed record Trial(string Name, string Scale, int Window, bool Filter, int Period,
    decimal Multiplier, int Trend, decimal Step, ReplayOptions Options, SignalStrategy Signals,
    Guid? ParentId = null, string? Change = null)
{
    internal Trial Normalize(Conditions form, Scenario scenario)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(Name);
        if (Window is not (3 or 5 or 7) || Period <= 0 || Multiplier <= 0 || Trend is < -1 or > 1 ||
            Options == null || Signals?.Entry?.Groups == null || Step <= 0 || Step >= (decimal)Options.TakeProfit)
        {
            throw new InvalidDataException("Проверьте параметры стратегии и шаг чувствительности.");
        }
        PriceStructure.Interval(Scale);
        var options = Options with
        {
            Budget = (double)form.Deposit, Side = form.Side, Leverage = form.Leverage,
            Reinvest = form.Reinvest / 100d, Calculation = "Full Candle",
            MakerFee = (double)scenario.Maker, TakerFee = (double)scenario.Taker, Slippage = (double)scenario.Slippage,
            Exit = Options.Exit ?? "fixed", StopBasis = Options.StopBasis ?? "anchor_additive",
        };
        // Планировщик требует непустой Exit даже при фиксированном TP. ReplayEngine в этом режиме
        // игнорирует сигнальные выходы. Канонизируем неиспользуемое поле до резервирования.
        var signals = options.Exit == "fixed" && !Signals.LegacyAddUsesExitSignals
            ? Signals with { Exit = Signals.Entry } : Signals;
        return this with { Options = options, Signals = signals };
    }

    internal IEnumerable<(string Parameter, decimal Value, Trial Trial)> Neighbours()
    {
        foreach (var value in new[] { (decimal)Options.TakeProfit - Step, (decimal)Options.TakeProfit + Step })
        {
            yield return ("takeProfit", value, this with { Options = Options with { TakeProfit = (double)value } });
        }
        if (Trend != 0)
        {
            foreach (var window in new[] { 3, 5, 7 }.Where(w => w != Window))
            {
                yield return ("window", window, this with { Window = window });
            }
            yield return ("filter", Filter ? 0 : 1, this with { Filter = !Filter });
        }
    }
}
