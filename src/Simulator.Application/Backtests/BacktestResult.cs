using System.Collections.Frozen;
using Simulator.Core.History;
using Simulator.Core.Replay;
using Simulator.Core.Signals;
using Simulator.Core.Veles;

namespace Simulator.Application.Backtests;

public sealed record BacktestResult(string Symbol, SignalStrategy Strategy, ReplayReport Report,
    IReadOnlyDictionary<string, string> InputSha256)
{
    public DateTimeOffset StartUtc => DateTimeOffset.FromUnixTimeMilliseconds(Report.StartMs);
    public DateTimeOffset EndUtc => DateTimeOffset.FromUnixTimeMilliseconds(Report.EndMs);
}
