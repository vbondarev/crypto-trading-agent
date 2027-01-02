namespace Simulator.Application.Studies;

internal sealed record SearchResult(Guid Agent, Guid Attempt, Guid Version, string Name, string Configuration,
    decimal Net, decimal MonthlyReturn, decimal Loss, decimal Fees, decimal Funding, decimal Slippage, int Trades,
    string? RiskFailure, Neighbour[] Sensitivity)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? RulesVersion { get; init; }
    public RiskEvidence? Risk { get; init; }
    public string? Evidence { get; init; }
    public decimal EquityDrawdown { get; init; }
    public decimal Floating { get; init; }
    public decimal OpenQuantity { get; init; }

    internal decimal? Drop(Neighbour n) => MonthlyReturn > 0 ? 100 * (MonthlyReturn - n.MonthlyReturn) / MonthlyReturn : null;

    internal string? Failure(Conditions form)
    {
        if (Risk == null)
        {
            return "NOT_EVALUABLE — отсутствует расчёт риска";
        }
        if (Risk.Check(form) is { } reason)
        {
            return reason;
        }
        if (RiskFailure != null)
        {
            return RiskFailure;
        }
        if (Trades <= 0)
        {
            return "Недостаточно данных о сделках";
        }
        if (MonthlyReturn < form.Gain)
        {
            return "Доходность ниже порога";
        }
        if (Loss > form.Loss)
        {
            return "Превышен МПУ";
        }
        if (Sensitivity.Length == 0 || Sensitivity.Any(n => Drop(n) == null))
        {
            return "Чувствительность не определена";
        }
        return Sensitivity.Any(n => Drop(n) > form.Sensitivity) ? "Превышено допустимое снижение доходности" : null;
    }
}
