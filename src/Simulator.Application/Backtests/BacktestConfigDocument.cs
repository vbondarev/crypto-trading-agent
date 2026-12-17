using System.Text.Json;
using Simulator.Core.Replay;
using Simulator.Core.Signals;

namespace Simulator.Application.Backtests;

internal sealed record BacktestConfigDocument(string Format, int SchemaVersion, JsonElement Market, JsonElement Period,
    JsonElement Data, ReplayOptions Options, SignalStrategy Strategy, BacktestServiceFeeModel? ServiceFeeModel = null);
