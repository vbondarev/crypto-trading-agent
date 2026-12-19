namespace Simulator.Application.Studies;

internal sealed record MarketCursor(int Index, long? Next, string[] Gaps, int Attempt, int Edge = 0);
