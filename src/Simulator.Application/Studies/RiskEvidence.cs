namespace Simulator.Application.Studies;

// Без денежной истории портфеля. Доли от минимального капитала за период.
internal sealed record RiskEvidence(bool Covered, bool Protected, bool Blocked, decimal? Drawdown,
    decimal? DailyLoss, bool HistoricalLimit, int OtherPositions, decimal Margin, decimal ProtectedLoss, decimal StressBuffer)
{
    internal string? Check(Conditions form)
    {
        if (!Covered || !Protected || Margin < 0 || ProtectedLoss < 0 || OtherPositions < 0)
        {
            return "NOT_EVALUABLE — нет подтверждённых условий риска, защиты или сделок";
        }
        if (Blocked || Drawdown >= 0.15m || DailyLoss >= 0.03m || HistoricalLimit ||
            OtherPositions >= 3 || form.Leverage is < 1 or > 5)
        {
            return "Нарушен лимит портфеля";
        }
        if (Margin > 0.30m)
        {
            return "Маржа с резервом превышает 30%";
        }
        if (ProtectedLoss > 0.05m)
        {
            return "Убыток с защитой превышает 5%";
        }
        return StressBuffer <= 0 ? "Недостаточный запас Cross при стрессе" : null;
    }
}
