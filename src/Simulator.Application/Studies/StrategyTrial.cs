using Simulator.Core.Replay;
using Simulator.Core.Signals;

namespace Simulator.Application.Studies;

internal sealed record StrategyTrial(string Name, string Scale, int Window, bool Filter, int Period,
    decimal Multiplier, int Trend, decimal Step, ReplayOptions Options, SignalStrategy Signals,
    Guid? ParentId = null, string? Change = null)
{
    internal StrategyTrial Normalize(Conditions form, Scenario scenario)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(Name);
        if (Window is not (3 or 5 or 7) || Period <= 0 || Multiplier <= 0 || Trend is < -1 or > 1 ||
            Options == null || Signals?.Entry?.Groups == null || Step <= 0)
        {
            throw new InvalidDataException("Проверьте параметры стратегии и шаг чувствительности.");
        }
        PriceStructure.Interval(Scale);
        var options = Options with
        {
            Grid = Options.Grid is { Mode: "SIMPLE", Offsets: [0], Weights: [1], OneFill: false,
                MaxRestingLimits: null, PullUp: null, LimitEntryPriority: "pull_up", LimitRounding: null,
                AllowEntryOnExitBar: false } ? null : Options.Grid,
            Budget = (double)form.Deposit, Side = form.Side, Leverage = form.Leverage,
            Reinvest = form.Reinvest / 100d, Calculation = "Full Candle",
            MakerFee = (double)scenario.Maker, TakerFee = (double)scenario.Taker, Slippage = (double)scenario.Slippage,
            Exit = Options.Exit ?? "fixed", StopBasis = Options.StopBasis ?? "anchor_additive",
        };
        // Планировщик требует непустой Exit даже при фиксированном TP. ReplayEngine в этом режиме
        // игнорирует сигнальные выходы. Канонизируем неиспользуемое поле до резервирования.
        var signals = options.Exit == "fixed" && !Signals.LegacyAddUsesExitSignals
            ? Signals with { Exit = Signals.Entry } : Signals;
        var target = options.Exit switch
        {
            "fixed" => options.TakeProfit,
            "signal" => options.SignalTakeThreshold ?? 0,
            "partial" => options.PartialExit?.Takes?.FirstOrDefault()?.Offset ?? 0,
            _ => 0,
        };
        if (target is <= 0 or >= 1 || Step >= (decimal)target || (decimal)target + Step >= 1 ||
            (double)((decimal)target - Step) == target || (double)((decimal)target + Step) == target)
        {
            throw new InvalidDataException("Нет действующего параметра чувствительности.");
        }
        options = options with
        {
            TakeProfit = options.Exit == "fixed" ? target : 0,
            SignalTakeThreshold = options.Exit == "signal" ? target : null,
        };
        return this with
        {
            Options = options, Signals = signals, Scale = Trend == 0 ? "M15" : Scale,
            Filter = Trend != 0 && Filter, Window = Trend == 0 ? 3 : Window,
            Period = Trend != 0 && Filter ? Period : 14, Multiplier = Trend != 0 && Filter ? Multiplier : 1,
        };
    }

    internal IEnumerable<(string Parameter, decimal Value, StrategyTrial Variant)> Neighbours()
    {
        foreach (var delta in new[] { -Step, Step })
        {
            if (Options.Exit == "partial")
            {
                var partial = Options.PartialExit!;
                var takes = partial.Takes.ToArray();
                var value = (decimal)takes[0].Offset + delta;
                takes[0] = takes[0] with { Offset = (double)value };
                yield return ("firstTakeOffset", value, this with { Options = Options with { PartialExit = partial with { Takes = takes } } });
            }
            else if (Options.Exit == "signal")
            {
                var value = (decimal)Options.SignalTakeThreshold!.Value + delta;
                yield return ("signalTakeThreshold", value, this with { Options = Options with { SignalTakeThreshold = (double)value } });
            }
            else
            {
                var value = (decimal)Options.TakeProfit + delta;
                yield return ("takeProfit", value, this with { Options = Options with { TakeProfit = (double)value } });
            }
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
