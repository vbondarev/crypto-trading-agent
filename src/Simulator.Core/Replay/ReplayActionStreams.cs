namespace Simulator.Core.Replay;

public sealed record ReplayActionStreams(long[] Adds, long[] Exits, long[] Stops);
