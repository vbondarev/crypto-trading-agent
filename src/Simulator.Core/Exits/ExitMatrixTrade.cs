using Simulator.Core.Replay;
using Simulator.Core.Signals;

namespace Simulator.Core.Exits;

public sealed record ExitMatrixTrade(string Pair, string Window, string Case, ResearchedTrade Trade);
