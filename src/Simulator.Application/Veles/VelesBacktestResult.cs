using Simulator.Application.Backtests;
using Simulator.Core.Veles;

namespace Simulator.Application.Veles;

public sealed record VelesBacktestResult(BacktestResult Backtest, VelesComparisonResult Comparison);
