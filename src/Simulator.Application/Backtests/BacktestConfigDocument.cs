using System.Text.Json;
using Simulator.Core;

namespace Simulator.Application;

internal sealed record BacktestConfigDocument(string Format, int SchemaVersion, JsonElement Market, JsonElement Period,
    JsonElement Data, ReplayOptions Options, SignalStrategy Strategy, BacktestServiceFeeModel? ServiceFeeModel = null);
