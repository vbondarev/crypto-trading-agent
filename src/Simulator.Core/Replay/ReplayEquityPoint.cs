using Simulator.Core.Veles;

namespace Simulator.Core.Replay;

public readonly record struct ReplayEquityPoint(long TimeMs, double Realized, double OpenNet, double TotalNet, double Budget);
