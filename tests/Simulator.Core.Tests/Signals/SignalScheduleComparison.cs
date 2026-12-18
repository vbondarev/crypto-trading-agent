using Simulator.Core.Signals;
using Simulator.Core.Tests.Fixtures;
using Simulator.Core.Tests.Replay;

namespace Simulator.Core.Tests.Signals;

internal static class SignalScheduleComparison
{
    internal static void Verify(SignalScheduleFixture fixture, SignalScheduleExpectation expected, ScheduledReplaySignals actual)
    {
        VerifyEvents(fixture.Replay.End, expected.Schedule, actual.Stages);
        foreach (var diagnostic in expected.Diagnostics)
        {
            VerifyDiagnostics(diagnostic, actual.Describe(diagnostic.TimeMs));
        }
    }

    internal static void VerifyEvents(long end, IReadOnlyDictionary<ReplaySignalStage, ExpectedSignalStage> expected,
        IReadOnlyDictionary<ReplaySignalStage, ScheduledSignalStage> actual)
    {
        ReplayComparison.Mismatch? first = null;
        foreach (var stage in expected.Keys.Union(actual.Keys))
        {
            try
            {
                var site = new Point(end, stage.ToString());
                var known = expected.TryGetValue(stage, out var a);
                var observed = actual.TryGetValue(stage, out var b);
                Exact(site, "наличие действия", known, observed);
                for (var i = 0; i < Math.Max(a!.Events.Length, b!.Events.Count); i++)
                {
                    long? left = i < a.Events.Length ? a.Events[i] : null;
                    long? right = i < b.Events.Count ? b.Events[i] : null;
                    Exact(site with { Time = Math.Min(left ?? long.MaxValue, right ?? long.MaxValue) }, "сигнал", left, right);
                }

                Exact(site, "статус покрытия", a.Coverage.Status, b.Coverage.Status);
                Exact(site, "число групп", a.Coverage.Groups.Count, b.Coverage.Groups.Count);
                for (var i = 0; i < a.Coverage.Groups.Count; i++)
                {
                    var group = site with { Name = $"{stage}, группа {i + 1}" };
                    Exact(group, "checked", a.Coverage.Groups[i].Checked, b.Coverage.Groups[i].Checked);
                    Exact(group, "undefined", a.Coverage.Groups[i].Undefined, b.Coverage.Groups[i].Undefined);
                }
            }
            catch (ReplayComparison.Mismatch error)
            {
                if (first is null || error.Time < first.Time)
                {
                    first = error;
                }
            }
        }

        if (first is not null)
        {
            throw first;
        }
    }

    private static void VerifyDiagnostics(ExpectedSignalDiagnostic expected,
        IReadOnlyDictionary<ReplaySignalStage, SignalStageSnapshot> actual)
    {
        foreach (var stage in expected.Stages.Keys.Union(actual.Keys))
        {
            var site = new Point(expected.TimeMs, stage.ToString());
            var known = expected.Stages.TryGetValue(stage, out var left);
            var observed = actual.TryGetValue(stage, out var right);
            Exact(site, "наличие действия", known, observed);
            Exact(site, "режим", left!.Mode, right!.Mode);
            Exact(site, "число групп", left.Groups.Count, right.Groups.Count);
            for (var i = 0; i < left.Groups.Count; i++)
            {
                var a = left.Groups[i];
                var b = right.Groups[i];
                var group = site with { Name = $"{stage}, группа {i + 1}" };
                Exact(group, "номер группы", a.Group, b.Group);
                Exact(group, "часы", string.Join(',', a.Intervals), string.Join(',', b.Intervals));
                Exact(group, "время последней проверки", a.CheckedAtMs, b.CheckedAtMs);
                Exact(group, "проверка на границе", a.CheckedAtEvent, b.CheckedAtEvent);
                Exact(group, "состояние группы", a.Matched, b.Matched);
                Exact(group, "число условий", a.Filters.Count, b.Filters.Count);
                for (var f = 0; f < a.Filters.Count; f++)
                {
                    var before = a.Filters[f];
                    var after = b.Filters[f];
                    var filter = group with { Name = $"{group.Name}, условие {f + 1}" };
                    Exact(filter, "сравнение", before.Operator, after.Operator);
                    Exact(filter, "состояние условия", before.Matched, after.Matched);
                    CompareOperand(filter, "левый", before.Left, after.Left);
                    CompareOperand(filter, "правый", before.Right, after.Right);
                    CompareOperand(filter, "предыдущий левый", before.PreviousLeft, after.PreviousLeft);
                    CompareOperand(filter, "предыдущий правый", before.PreviousRight, after.PreviousRight);
                }
            }
        }
    }

    private static void CompareOperand(Point point, string field, SignalOperandSnapshot? left, SignalOperandSnapshot? right)
    {
        Exact(point, field + " операнд", left?.Argument, right?.Argument);
        Exact(point, field + " время закрытия", left?.CandleCloseMs, right?.CandleCloseMs);
        if (left?.Value is { } a && right?.Value is { } b)
        {
            if (!(Math.Abs(a - b) <= S01Fixture.MoneyTolerance))
            {
                throw Error(point, field + " значение", a, b);
            }
        }
        else
        {
            Exact(point, field + " значение", left?.Value, right?.Value);
        }
    }

    private static void Exact<T>(Point site, string field, T left, T right)
    {
        if (!EqualityComparer<T>.Default.Equals(left, right))
        {
            throw Error(site, field, left, right);
        }
    }

    private static ReplayComparison.Mismatch Error<T>(Point site, string field, T left, T right) =>
        new(site.Time, FormattableString.Invariant(
            $"{DateTimeOffset.FromUnixTimeMilliseconds(site.Time):O} | {site.Name} | {field} | Эталон: {(object?)left ?? "нет"} | C#: {(object?)right ?? "нет"}"));

    private readonly record struct Point(long Time, string Name);
}
