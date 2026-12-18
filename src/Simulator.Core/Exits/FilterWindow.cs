using Simulator.Core.Replay;
using Simulator.Core.Signals;

namespace Simulator.Core.Exits;

internal sealed record FilterWindow(string Label, long Start, long End, Dictionary<string, ScheduledSignalStage> Filters);
