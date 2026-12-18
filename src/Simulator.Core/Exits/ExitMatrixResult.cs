using Simulator.Core.Replay;
using Simulator.Core.Signals;

namespace Simulator.Core.Exits;

public sealed record ExitMatrixResult(long StartMs, long EndMs, long ValidationStartMs, int FundingRecords, int CombinationsPerPair,
    IReadOnlyList<ExitPairReport> Pairs, IReadOnlyList<ExitMatrixRow> Matrix, IReadOnlyList<ExitMatrixTrade> Trades);
