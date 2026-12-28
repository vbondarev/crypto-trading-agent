using System.Text.Json;
using Simulator.Application.Studies;
using Simulator.Contracts.Studies;
using Simulator.WebApi.Integrations;
using Xunit;

namespace Simulator.Postgres.Tests;

public sealed class StatisticalReviewTests
{
    [Fact]
    public void RecoveryPreservesAttemptAndOnlyTransientFailureAllowsAnother()
    {
        var date = DateTimeOffset.UnixEpoch;
        var form = new Conditions("BTCUSDT", "LONG", date, date.AddDays(40), 50, 500, 5, 50, 10, 10, 20);
        var run = new Research("test", form, "v", 0);
        StatisticalReview? Begin(object input) => MarketMcp.Begin(run, JsonSerializer.SerializeToElement(input));
        var state = Begin(new { })!;
        Assert.Equal(1, state.Attempt);
        run = run with { Statistics = state };
        Assert.Null(Begin(new { }));
        run = ResearchTransitions.Transition(run, new(CoordinatorStatus.Lost));
        state = Begin(new { })!;
        Assert.Equal(1, state.Attempt);
        Assert.Equal(run.Generation, state.Generation);
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            var next = new { id = state.Id, attempt, key = attempt.ToString() };
            run = run with { Statistics = state with { State = "failed" } };
            Assert.Null(Begin(next));
            run = run with { Statistics = state with { State = "retry" } };
            Assert.Null(Begin(new { id = state.Id, attempt, key = "initial" }));
            if (attempt == 3)
            {
                Assert.Null(Begin(next));
                break;
            }
            state = Begin(next)!;
            Assert.Equal(attempt + 1, state.Attempt);
        }
        run = run with { Cancelling = true };
        Assert.Same(run, ResearchTransitions.Transition(run, new(CoordinatorStatus.Done)));
    }

    [Fact]
    public void DirectionsKeepSearchOpenAndPrioritizeEvidence()
    {
        var cards = Enumerable.Range(0, 4).ToDictionary(i => i, i =>
            new HypothesisReport.Card(i, i, [], 0, 0, 0, 0, null, null, [], [], 0, 0, [], [], [], []));
        var report = new HypothesisReport.Result("r", "v", "p", "t", "test", [], new(), 4, 4, [1, 1, 1, 1], cards, [], []);
        static object Idea(int card, string? fresh = null) =>
            new { card, question = "Сравнить объём", reason = "Возможна связь с реакцией",
                conflicts = "Данные расходятся", limits = "Внутри подбора", revisit = "После уточнения времени", fresh };
        string? Check(params object[] directions) => MarketMcp.Validate(JsonSerializer.SerializeToElement(
            new { manifest = "m", explanation = "Ограничено покрытие", directions }), "m", report);
        Assert.Null(Check(Idea(0), Idea(1), Idea(-1), Idea(2, "Исправлено смещение времени"), Idea(3)));
        Assert.Equal("directions.fresh", Check(Idea(0), Idea(2)));
        Assert.Equal("directions.priority", Check(Idea(1), Idea(0)));
        Assert.Equal("directions.card", Check(Idea(0), Idea(4)));
        Assert.Equal("directions.priority", Check());
        report = report with { Counts = [0, 1, 1, 2] };
        Assert.Null(Check());
    }
}
