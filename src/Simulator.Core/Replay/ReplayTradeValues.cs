namespace Simulator.Core.Replay;

internal sealed record EvaluatedTrade(long SignalMs, double PeakNet);
internal sealed class ReplayTradeValues(bool keepMinuteValues)
{
    private long signal;
    private double? peak;
    internal List<EvaluatedTrade> Trades { get; } = [];
    internal Dictionary<long, double> Values { get; } = [];

    internal void OnOpen(long time)
    {
        signal = time;
        peak = null;
    }

    internal void OnMinute(long time, double net)
    {
        peak = Math.Max(peak ?? net, net);
        if (keepMinuteValues)
        {
            Values[time] = net;
        }
    }

    internal void OnClose(long time, double net)
    {
        Trades.Add(new(signal, Math.Max(peak ?? net, net)));
        if (keepMinuteValues)
        {
            Values[time] = net;
        }
    }
}
