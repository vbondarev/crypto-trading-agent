namespace Simulator.Core.Replay;

public sealed record ReplayTradeStatistics(double Notional, double Fees, double TradeMpu)
{
    // Начисление в момент полного закрытия. Формат прежних выгрузок сохраняется.
    [System.Text.Json.Serialization.JsonIgnore]
    public double ServiceFee { get; init; }
}
