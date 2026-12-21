namespace Simulator.Application.Diagnostics;

// В журнал передаём только роль инструмента, без значений формы и дат исследования.
internal readonly record struct CandleProgress
{
    public CandleProgress(string symbol, int minutes, long from, long to, long? covered = null)
    {
        Role = symbol switch { "BTCUSDT" => "BTC", "ETHUSDT" => "ETH", _ => "Selected" };
        Minutes = minutes;
        Expected = (to - from) / (minutes * 60000L);
        Covered = covered;
    }

    public string Role { get; }
    public int Minutes { get; }
    public long Expected { get; }
    public long? Covered { get; init; }
}
