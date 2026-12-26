namespace Simulator.Application.Storage.CandleHistory;

internal sealed record Minute(string Symbol, long Opened, long Closed, long Available,
    decimal? Open, decimal? High, decimal? Low, decimal? Close, decimal? Volume, string Source);
