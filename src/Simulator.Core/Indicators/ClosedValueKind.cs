using Simulator.Core.Replay;

namespace Simulator.Core.Indicators;

public enum ClosedValueKind
{
    Constant,
    Candle,
    ExponentialMovingAverage,
    RelativeStrengthIndex,
    MoneyFlowIndex,
    MacdTrend,
    ParabolicSar,
    Research,
}
