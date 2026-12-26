namespace Simulator.Application.Storage.CandleHistory;

internal readonly record struct BlockKey(string Symbol, int Minutes, long Start, long Revision)
{
    public static long Width(int minutes) => (minutes == 1 ? 1L : 30L) * 86400000;
    public long End => Start + Width(Minutes);
    public override string ToString() => $"Bybit:linear:{Symbol}:{Minutes}:{Start}:{Revision}";
}
