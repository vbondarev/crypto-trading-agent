using Simulator.Core;

namespace Simulator.Application;

public sealed record VelesBacktestResult(BacktestResult Backtest, VelesComparisonResult Comparison);
