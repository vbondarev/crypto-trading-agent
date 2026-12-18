using System.Collections.Concurrent;
using Simulator.Core.History;
using Simulator.Core.Replay;
using Simulator.Core.Signals;

namespace Simulator.Core.Indicators;

public sealed record ClosedIndicatorSpec(ClosedValueKind Kind, int IntervalMinutes = 0)
{
    public CandleField Field { get; init; } = CandleField.Close;
    public int Period { get; init; }
    public int Fast { get; init; }
    public int Slow { get; init; }
    public double Start { get; init; }
    public double Increment { get; init; }
    public double Maximum { get; init; }
    public double Constant { get; init; }
    public ResearchIndicator? ResearchModel { get; init; }

    public static ClosedIndicatorSpec ForResearch(string name, int intervalMinutes,
        IReadOnlyDictionary<string, object?>? parameters = null) =>
        new(ClosedValueKind.Research, intervalMinutes) { ResearchModel = ResearchIndicator.Create(name, parameters) };
}
