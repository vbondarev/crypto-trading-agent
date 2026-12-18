namespace Simulator.Core.Replay;

public sealed record InstrumentRules(decimal PriceTick, double QuantityStep, double MinimumQuantity, double MinimumNotional)
{
    public int? PriceScale { get; init; }
}
