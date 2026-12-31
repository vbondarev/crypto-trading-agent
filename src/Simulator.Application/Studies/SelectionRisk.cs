using Simulator.Core.Replay;

namespace Simulator.Application.Studies;

internal sealed class SelectionRisk(Conditions form, Scenario scenario, StrategyTrial trial)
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

    internal decimal EquityDrawdown { get; private set; }

    internal void Mark(MinuteState m, decimal accruedService)
    {
        var equity = scenario.Equity + (decimal)m.Equity - accruedService;
        peak = Math.Max(peak, equity);
        EquityDrawdown = Math.Max(EquityDrawdown, peak - equity);
        drawdown |= equity <= peak * 0.85m;
        minEquity = Math.Min(minEquity, equity);
        worstFunding = Math.Max(worstFunding, -(decimal)m.Funding);
    }

    internal RiskEvidence Evidence(int tradeCount, decimal maxNotional)
    {
        var offsets = trial.Options.Grid?.Offsets;
        var depth = offsets is { Length: > 0 } ? (decimal)offsets.Max() : 0m;
        var full = Math.Max(maxExposure, maxNotional);
        var costs = Math.Max(worstFunding, scenario.FundingBound) + scenario.CostReserve +
            full * (2 * Math.Max(scenario.Maker, scenario.Taker) + scenario.WorstFillGap);
        var shocks = new[] { 0.15m, scenario.FixedShock, scenario.AdaptiveShock, scenario.HistoricalShock, scenario.ReverseShock };
        var buffer = shocks.Min(shock => minEquity - scenario.CorrelatedLoss - scenario.OtherMargin - costs -
            full * shock - full * (1 + shock) * scenario.MaintenanceRate);
        var denominator = minEquity > 0 ? minEquity : 1;
        return new(minEquity > 0 && scenario.Covers(form) && tradeCount > 0,
            trial.Options.Stop > 0, scenario.Blocked, scenario.Drawdown, scenario.DailyLoss, drawdown,
            scenario.OtherPositions, (full / form.Leverage + costs + scenario.OtherMargin) / denominator,
            (full * (depth + (decimal)(trial.Options.Stop ?? 0)) + costs) / denominator, buffer / denominator);
    }
}
