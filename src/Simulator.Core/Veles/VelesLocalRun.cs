using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using Simulator.Core.Replay;

namespace Simulator.Core.Veles;

public sealed record VelesLocalRun(string Name, long StartMs, long EndMs, IReadOnlyList<ClosedTrade> Trades,
    OpenPosition? Position, double PlatformClosedNet, double PlatformHeaderNet, double OpenDealFees, double TradeMpu,
    double? MinuteCloseMpu, double EquityDrawdown, int StopExits, double EconomicNet, MinuteCloseMpuBasis? MpuBasis)
{
    public static VelesLocalRun FromReport(string name, ReplayReport report)
    {
        var statistics = report.Statistics;
        return new(name, report.StartMs, report.EndMs, report.Replay.Trades, report.Replay.Position, statistics.PlatformClosedNet,
            statistics.PlatformHeaderNet, statistics.OpenDealFees, statistics.TradeMpu, statistics.MinuteCloseMpu,
            statistics.EquityDrawdown, statistics.StopExits, statistics.EconomicNet, statistics.MinuteCloseBasis);
    }
}
