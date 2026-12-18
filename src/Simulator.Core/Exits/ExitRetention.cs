namespace Simulator.Core.Exits;

public sealed record ExitRetention(int Trades, double? GivebackMedianUsdt, double? GivebackMeanUsdt,
    double GivebackTotalUsdt, int MissedEvaluable, double? MissedMedianUsdt, double MissedTotalUsdt, int ExitsWithMissedMove);
