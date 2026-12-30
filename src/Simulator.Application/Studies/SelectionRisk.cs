using Simulator.Core.Replay;

namespace Simulator.Application.Studies;

internal sealed class SelectionRisk(Conditions form, Scenario scenario, Trial trial)
{
    private decimal planned;
    private decimal maxExposure;
    private decimal traded;
    private decimal minEquity = scenario.Equity;
    private decimal worstFunding;
    private decimal peak = scenario.Equity;
    private bool drawdown;

    internal void Observe(GridEvent e)
    {
        if (e.Kind == "plan")
        {
            if (e.Order == 0)
            {
                planned = 0;
            }
            planned += (decimal)e.Price!.Value * (decimal)e.Quantity!.Value;
        }
        if (e.Kind is "fill" or "exit" or "take")
        {
            var value = (decimal)e.Price!.Value * (decimal)e.Quantity!.Value;
            traded = e.Kind == "fill" ? traded + value : Math.Max(0, traded - value);
            maxExposure = Math.Max(maxExposure, Math.Max(planned, traded));
            if (e.Kind != "fill" && e.Leg == null)
            {
                traded = 0;
            }
        }
    }

    internal void Mark(MinuteState m)
    {
        var equity = scenario.Equity + (decimal)m.Equity;
        peak = Math.Max(peak, equity);
        drawdown |= equity <= peak * 0.85m;
        minEquity = Math.Min(minEquity, equity);
        worstFunding = Math.Max(worstFunding, -(decimal)m.Funding);
    }

    internal string? Check(ReplayReport report)
    {
        if (!scenario.Covers(form) || trial.Options.Stop is not > 0 || report.Replay.Trades.Count == 0)
        {
            return "NOT_EVALUABLE — нет подтверждённых условий риска, защиты или сделок";
        }
        if (scenario.Blocked || scenario.Drawdown >= 0.15m || scenario.DailyLoss >= 0.03m || drawdown ||
            scenario.OtherPositions >= 3 || form.Leverage is < 1 or > 5)
        {
            return "Нарушен лимит портфеля";
        }
        var offsets = trial.Options.Grid?.Offsets;
        var depth = offsets is { Length: > 0 } ? (decimal)offsets.Max() : 0m;
        var full = Math.Max(maxExposure, (decimal)report.Statistics.MaxNotional);
        var costs = Math.Max(worstFunding, scenario.FundingBound) + scenario.CostReserve +
            full * (2 * Math.Max(scenario.Maker, scenario.Taker) + scenario.WorstFillGap);
        if (full / form.Leverage + costs + scenario.OtherMargin > minEquity * 0.30m)
        {
            return "Маржа с резервом превышает 30%";
        }
        if (full * (depth + (decimal)trial.Options.Stop.Value) + costs > minEquity * 0.05m)
        {
            return "Убыток с защитой превышает 5%";
        }
        // Консервативная проверка покрытия на каждой границе с пиковым объёмом и минимальным капиталом.
        foreach (var shock in new[] { 0.15m, scenario.FixedShock, scenario.AdaptiveShock, scenario.HistoricalShock, scenario.ReverseShock })
        {
            var remaining = minEquity - scenario.CorrelatedLoss - scenario.OtherMargin - costs - full * shock;
            if (remaining <= full * (1 + shock) * scenario.MaintenanceRate)
            {
                return "Недостаточный запас Cross при стрессе";
            }
        }
        return null;
    }
}
