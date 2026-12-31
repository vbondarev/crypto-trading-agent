using System.Text.Json.Serialization;

namespace Simulator.Application.Studies;

// Границы для всего интервала и всей сетки. Доли единицы, денежные величины в USDT.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record Scenario(string Source, string Revision, string Symbol, string Side,
    DateTimeOffset From, DateTimeOffset Until, decimal Equity, decimal Maker, decimal Taker,
    decimal Slippage, decimal ServiceCap, decimal ServiceShare, decimal OtherMargin,
    int OtherPositions, decimal CostReserve, decimal WorstFillGap, decimal FundingBound,
    decimal MaintenanceRate, decimal FixedShock, decimal AdaptiveShock, decimal HistoricalShock,
    decimal ReverseShock, decimal CorrelatedLoss, bool Blocked, decimal? DailyLoss, decimal? Drawdown)
{
    internal bool Covers(Conditions f) =>
        !string.IsNullOrWhiteSpace(Source) && !string.IsNullOrWhiteSpace(Revision) &&
        Symbol == f.Symbol && Side == f.Side && From <= f.Start && Until >= f.End &&
        Equity == f.Capital && Equity > 0 && Maker >= 0 && Taker >= 0 && Slippage >= 0 &&
        ServiceCap >= 0 && ServiceShare >= 0 && OtherMargin >= 0 && OtherPositions >= 0 &&
        CostReserve >= 0 && WorstFillGap >= Slippage && FundingBound >= 0 && MaintenanceRate is > 0 and < 1 &&
        FixedShock > 0 && AdaptiveShock > 0 && HistoricalShock > 0 && ReverseShock > 0 && CorrelatedLoss >= 0;
}
