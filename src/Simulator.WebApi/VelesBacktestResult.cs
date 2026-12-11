using Simulator.Core;

namespace Simulator.WebApi;

public sealed record VelesBacktestResult(BacktestResult Backtest, VelesComparisonResult Comparison);
