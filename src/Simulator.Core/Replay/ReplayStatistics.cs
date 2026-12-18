using Simulator.Core.Veles;

namespace Simulator.Core.Replay;

public sealed record ReplayStatistics(double EquityDrawdown, double TradeMpu, double NetMarkMpu, double MinuteCloseMpu,
    double MaxNotional, double OccupiedPercent, int Wins, int MaxLosingStreak, double MaxHours, int StopExits,
    int RawEntrySignals, double PlatformClosedNet, double OpenDealFees, double PlatformHeaderNet,
    double? ProfitFactor, double ServiceFee, double EconomicNet, ClosedBalanceStatistics ClosedBalance,
    double? OpenTradeMpu, MinuteCloseMpuBasis? MinuteCloseBasis)
{
    public VelesTickOpenMpu? VelesOpenMpu { get; init; }
}
