using Simulator.Core.History;
using Simulator.Core.Indicators;

namespace Simulator.Core.Signals;

public sealed class ScheduledSignalStage
{
    private readonly BoundSignalGroup[] groups;

    internal ScheduledSignalStage(SignalScheduleMode mode, BoundSignalGroup[] groups)
    {
        Mode = mode;
        this.groups = groups;
        var events = new SortedSet<long>();
        var coverage = new SignalGroupCoverage[groups.Length];
        for (var i = 0; i < groups.Length; i++)
        {
            var group = groups[i];
            var undefined = 0;
            foreach (var time in group.Times)
            {
                var state = group.StateAt(time);
                if (state is true)
                {
                    events.Add(time);
                }
                else if (state is null)
                {
                    undefined++;
                }
            }
            coverage[i] = new(group.Times.Length, undefined);
        }

        Events = Array.AsReadOnly(events.ToArray());
        var status = coverage.Any(group => group.Checked == 0 || group.Undefined > 0) ? CoverageCode.Incomplete : CoverageCode.Complete;
        Coverage = new(status, Array.AsReadOnly(coverage));
    }

    public SignalScheduleMode Mode { get; }
    public IReadOnlyList<long> Events { get; }
    public SignalStageCoverage Coverage { get; }

    internal SignalStageSnapshot Describe(long timeMs) => new(Mode,
        groups.Select((group, i) => group.Describe(i + 1, timeMs)).ToArray());
}
