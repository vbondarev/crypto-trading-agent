using Simulator.Core.Replay;
using Simulator.Core.Signals;

namespace Simulator.Core.Exits;

public sealed class ExitFilterPreparation
{
    internal ExitFilterPreparation(ExitResearchData data, ExitResearchPlan plan, FilterWindow[] windows)
    {
        Data = data;
        Plan = plan;
        Windows = windows;
    }

    internal ExitResearchData Data { get; }
    internal ExitResearchPlan Plan { get; }
    internal FilterWindow[] Windows { get; }
}
