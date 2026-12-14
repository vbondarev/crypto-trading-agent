using Simulator.Core;

namespace Simulator.Application;

public sealed record BacktestRequest(string ManifestPath, string Symbol, DateTimeOffset Start, DateTimeOffset End,
    ReplayOptions Options, SignalStrategy Strategy)
{
    public BacktestServiceFeeModel? ServiceFeeModel { get; init; }
}
