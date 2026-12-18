namespace Simulator.Core.Replay;

public sealed record ReplayOptions(double Budget, double Leverage, double MakerFee, double TakerFee, double TakeProfit,
    string Calculation = "Full Candle", string Side = "LONG", string Exit = "fixed", bool NextOpen = true,
    double FirstOrderOffset = 0, double? Stop = null, double Reinvest = 0, double Slippage = 0)
{
    public GridOptions? Grid { get; init; }
    public string StopBasis { get; init; } = "anchor_additive";
    public bool StopClose { get; init; }
    public double? SignalTakeThreshold { get; init; }
    public SignalProtection? SignalStop { get; init; }
    public PartialExitOptions? PartialExit { get; init; }
}
