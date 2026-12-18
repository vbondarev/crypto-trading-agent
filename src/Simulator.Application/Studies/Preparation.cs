namespace Simulator.Application.Studies;

internal sealed record Preparation(Dictionary<string, long> Counts, long Required, string? Symbol = null,
    long From = 0, long To = 0, bool Retry = false, bool Resumed = false, bool Space = false);
