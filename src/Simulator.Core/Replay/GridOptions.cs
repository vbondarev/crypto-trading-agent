namespace Simulator.Core.Replay;

public sealed record GridOptions(double[] Offsets, double[] Weights, string Mode = GridCode.Simple,
    bool OneFill = false, int? MaxRestingLimits = null, double? PullUp = null,
    string LimitEntryPriority = "pull_up", string? LimitRounding = null, bool AllowEntryOnExitBar = false);
