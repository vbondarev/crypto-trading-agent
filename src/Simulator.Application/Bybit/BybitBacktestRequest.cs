namespace Simulator.Application.Bybit;

public sealed record BybitBacktestRequest(string Symbol, DateTimeOffset Start, DateTimeOffset End,
    DateTimeOffset HistoryStart, string TemplatePath, string OutputDirectory);
