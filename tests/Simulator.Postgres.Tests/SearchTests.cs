using Simulator.Application.Studies;
using Simulator.Contracts.Studies;
using Xunit;

namespace Simulator.Postgres.Tests;

public sealed class SearchTests
{
    private static readonly Conditions Form = new("AAAUSDT", "LONG", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddDays(1),
        100, 1000, 1, 0, 10, 10, 20);

    private static SearchResult Card(Guid id, decimal net) => new(id, Guid.NewGuid(), Guid.NewGuid(), "entry", "{}", net,
        10, 10, 1, -2, 0.1m, 1, null, [new("tp", 1, 8)])
        { Risk = new(true, true, false, null, null, false, 1, 0.30m, 0.05m, 0.001m) };

    [Fact]
    public void LimitsUseUnroundedValuesAndRequireEvidence()
    {
        var card = Card(Guid.NewGuid(), 50);
        Assert.Null(card.Failure(Form));
        Assert.Null(card.Failure(Form with { Gain = 9.99m, Loss = 10.01m, Sensitivity = 20.01m }));
        Assert.NotNull(card.Failure(Form with { Gain = 10.00001m }));
        Assert.NotNull(card.Failure(Form with { Loss = 9.99999m }));
        Assert.NotNull(card.Failure(Form with { Sensitivity = 19.99999m }));
        Assert.NotNull((card with { Sensitivity = [new("tp", 1, null)] }).Failure(Form));
        Assert.NotNull((card with { MonthlyReturn = 0 }).Failure(Form with { Gain = 0 }));
        Assert.NotNull((card with { Sensitivity = [new("tp", 1, 11), new("tp", 2, 7)] }).Failure(Form));
        Assert.NotNull((card with { RiskFailure = "NOT_EVALUABLE" }).Failure(Form));
    }

    [Fact]
    public void FifteenFinalistsRecheckedWithTieAndNewLeader()
    {
        var agents = Enumerable.Range(0, 5).Select(_ => Guid.NewGuid()).ToArray();
        var rows = agents.SelectMany(a => Enumerable.Range(1, 12).Select(i => Card(a, i))).ToArray();
        var candidate = Card(agents[0], 500);
        var intruder = candidate with { Risk = candidate.Risk! with { Margin = 0.30001m } };
        Assert.Null(intruder.RiskFailure);
        Assert.NotNull((candidate with { Risk = null }).Failure(Form));
        Assert.NotNull((candidate with { Risk = candidate.Risk! with { StressBuffer = 0 } }).Failure(Form));
        var top = SearchRanking.Rank(Form, [intruder, .. rows, .. rows]);
        Assert.Equal(15, top.Length);
        Assert.Equal(new[] { 1, 6, 11 }, top.Select(t => t.Rank).Distinct());
        Assert.Equal(new decimal[] { 12, 11, 10 }, top.Select(t => t.Result.Net).Distinct());
        var tie = Card(agents[0], 10) with { Attempt = Guid.Empty, Loss = 9 };
        Assert.Contains(SearchRanking.Rank(Form, rows.Append(tie).Reverse()), x => x.Result == tie);
        Assert.Single(SearchRanking.Rank(Form, [tie]));
        Assert.Empty(SearchRanking.Rank(Form, [intruder]));
    }

    [Fact]
    public void QueueSurvivesRoundTripAndDoesNotRestart()
    {
        var board = SearchBoard.Create(Enumerable.Range(1, 5).Select(i => new Proposal("a" + i, "b", "c", "d", "e", "f")).ToArray());
        var ids = board.Jobs.Select(j => j.Id).ToHashSet();
        Assert.Null(board.Select(new HashSet<Guid>()));
        Assert.Null(board.Select(new HashSet<Guid> { Guid.NewGuid() }));
        Assert.All(board.Jobs, j => Assert.False(j.Active));
        var queue = board.Select(ids)!;
        Assert.Equal(2, queue.Dispatch(2).Jobs.Count(j => j.Phase == SearchPhase.Running));
        var current = SearchBoard.Read(queue.Dispatch(3).Encode());
        Assert.Equal(3, current.Jobs.Count(j => j.Phase == SearchPhase.Running));
        Assert.Equal(2, current.Jobs.Count(j => j.Phase == SearchPhase.Queued));
        current.Jobs[0] = current.Jobs[0] with { Phase = SearchPhase.Done, Reason = "stop" };
        Assert.Equal(current.Jobs, current.Select(ids)!.Jobs);
        var cancelled = current.Cancel().Dispatch(3);
        Assert.Equal("stop", cancelled.Jobs[0].Reason);
        Assert.DoesNotContain(cancelled.Jobs, j => j.Active);
        Assert.Throws<InvalidDataException>(() => SearchBoard.Create([new("a", "b", "", "d", "e", "f")]));
    }

    [Fact]
    public void RealizedIncludesEachFlowOnceAndSeasonsNeverOverlapSelection()
    {
        Assert.Equal(93m, TrialReplay.Realized(100, 2, -3, 2));
        Assert.Equal(99m, TrialReplay.Realized(100, 2, 3, 2));
        var start = new DateTimeOffset(2026, 12, 15, 9, 0, 0, TimeSpan.FromHours(3));
        var form = Form with { Start = start, End = start.AddMonths(1) };
        var years = WebApi.Integrations.SearchSimulation.Seasons(form, start.AddYears(-3)).ToArray();
        Assert.Equal(3, years.Length);
        Assert.Equal(2025, years[0].Start.Year);
        Assert.Equal(2026, years[0].End.Year);
        Assert.All(years, p => Assert.True(p.End <= start));
        Assert.Equal(2, WebApi.Integrations.SearchSimulation.Seasons(form with { End = start.AddMonths(16) }, start.AddYears(-3)).Count());
    }

    [Fact]
    public void MonthWeightUsesMoscowCalendarIncludingIdleDays()
    {
        var start = DateTimeOffset.Parse("2024-01-16T12:00:00+03:00", System.Globalization.CultureInfo.InvariantCulture);
        var months = TrialReplay.Months(start, start.AddDays(44.5)).ToArray();
        Assert.Equal(new decimal[] { 0.5m, 1 }, months.Select(x => x.Weight));
        Assert.Equal(months[0].End, months[1].Start);
        var end = months[1].End;
        var exits = new[] { months[0].End.ToUnixTimeMilliseconds(), end.ToUnixTimeMilliseconds() };
        Assert.False(TrialReplay.IncludesExit(exits[0], months[0].End, end));
        Assert.All(exits, time => Assert.True(TrialReplay.IncludesExit(time, end, end)));
    }
}
