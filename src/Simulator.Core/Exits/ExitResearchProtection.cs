using Simulator.Core.Replay;
using Simulator.Core.Signals;

namespace Simulator.Core.Exits;

public sealed record ExitResearchProtection(string Id, string? Filter = null, double? Offset = null);
