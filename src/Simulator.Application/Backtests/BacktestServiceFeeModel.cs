namespace Simulator.Application.Backtests;

public sealed record BacktestServiceFeeModel(double MonthlyCapUsdt, double PositiveGrossShare)
{
    internal void Validate(string path)
    {
        if (!double.IsFinite(MonthlyCapUsdt) || MonthlyCapUsdt < 0)
        {
            throw new InvalidDataException($"{path}: service_fee_model.monthly_cap_usdt must be finite and nonnegative.");
        }

        if (!double.IsFinite(PositiveGrossShare) || PositiveGrossShare < 0)
        {
            throw new InvalidDataException($"{path}: service_fee_model.positive_gross_share must be finite and nonnegative.");
        }
    }
}
