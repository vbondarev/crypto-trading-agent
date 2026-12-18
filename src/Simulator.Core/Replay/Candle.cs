namespace Simulator.Core.Replay;

public readonly record struct Candle(long StartMs, double Open, double High, double Low, double Close);
