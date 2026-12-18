namespace Simulator.Core.Signals;

public readonly record struct SignalCacheStatistics(int Count, long Hits, long Misses, long Evictions);
