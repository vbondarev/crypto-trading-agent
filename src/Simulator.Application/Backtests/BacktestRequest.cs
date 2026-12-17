using Simulator.Core.Replay;
using Simulator.Core.Signals;

namespace Simulator.Application.Backtests;

public sealed record BacktestRequest(string ManifestPath, string Symbol, DateTimeOffset Start, DateTimeOffset End,
    ReplayOptions Options, SignalStrategy Strategy)
{
    public BacktestServiceFeeModel? ServiceFeeModel { get; init; }
}
