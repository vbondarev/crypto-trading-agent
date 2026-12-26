using Simulator.Application.Studies;
using Xunit;
using Simulator.Application.Storage.CandleHistory;
using Simulator.Application.Storage.Repositories;

namespace Simulator.Core.Tests.Application;

public sealed class NewsTests
{
    private const long Hour = MarketInput.Hour;

    [Fact]
    public void RevisionAtCutoffAndFutureOutcomeAreExcluded()
    {
        var item = new Publication("Bybit", "https://announcements.bybit.com/a", "SOL listing", "v1", "Bybit", 1, Topic: "a", Phase: "Анонс", Occurred: 50);
        var first = new Publication.Revision("1", item, 2, 2, "archive");
        var copy = first with { Id = "2", Item = item with { Source = "OKX", Text = "copy", Url = "https://www.okx.com/a" } };
        var edit = first with { Id = "3", Available = 10, Item = item with { Text = "future" } };
        var outcome = first with { Id = "4", Item = item with { Phase = "Факт" } };
        var another = first with { Id = "5", Item = item with { Topic = "b", Url = "https://announcements.bybit.com/b" } };
        var found = NewsAnalysis.Select([first, first, copy, edit, outcome, another], ["Bybit", "OKX"], "SOLUSDT", 0, 10);
        Assert.Equal(2, found.Length);
        Assert.Equal(["1", "2"], found[0].Versions.Select(x => x.Id));
        Assert.Empty(NewsAnalysis.Select([first], ["Bybit"], "SOLUSDT", 0, 2));
        Assert.Empty(NewsAnalysis.Select([first], ["Bybit"], "ETHUSDT", 0, 10));
    }

    [Fact]
    public void ControlsAreSelectedBeforeLookingAtTheReaction()
    {
        const long week = 168 * Hour;
        const long at = 3 * week + 3 * Hour;
        var facts = new[] { new NewsAnalysis.Fact("a", at, []), new NewsAnalysis.Fact("b", at + 24 * Hour, []) };
        NewsAnalysis.Report Calculate(decimal outcome, bool covered)
        {
            var bars = new List<Minute>();
            foreach (var fact in facts)
            {
                for (int offset = 0; offset <= 3; offset++)
                {
                    var t = fact.Time - offset * week;
                    foreach (long hour in new[] { t - 2 * Hour, t - Hour, t })
                    {
                        bars.Add(new("BTCUSDT", hour, hour + Hour, hour + Hour, 100, 160, 40,
                            hour == t ? outcome : 100, 5, MarketInput.HourSource));
                    }
                }
            }
            return NewsAnalysis.Calculate(facts, covered ? [new Publication.Coverage("Bybit", "test", 0, at + 30 * Hour)] : [],
                [new MarketInput("BTCUSDT", bars.ToArray(), [], "", false)], 0, at + 30 * Hour, TestContext.Current.CancellationToken);
        }
        var positive = Calculate(150, true);
        var negative = Calculate(50, true);
        Assert.All(positive.Events, e =>
        {
            Assert.Equal(3, e.Reaction.Controls);
            Assert.Equal(50m, e.Reaction.Placebo!.Price);
            Assert.DoesNotContain(e.Reaction.Comparisons, c => c.Name == "BTCUSDT");
        });
        Assert.All(negative.Events, e => Assert.Equal(3, e.Reaction.Controls));
        Assert.Contains("исключении", positive.Summary);
        Assert.Contains("Недостаточно", Calculate(150, false).Summary);
    }

    [Fact]
    public void ReactionAndDifferencesAreInPercentagePoints()
    {
        static MarketInput Series(string symbol, int close, int volume)
        {
            var prior = new Minute(symbol, 0, Hour, Hour, 100, 110, 90, 100, 100, MarketInput.HourSource);
            return new(symbol, [prior, prior with { Opened = Hour, Closed = 2 * Hour, Available = 2 * Hour, Close = close, Volume = volume }], [], "", false);
        }
        var inputs = new[] { Series("SOLUSDT", 105, 150), Series("BTCUSDT", 102, 120), Series("ETHUSDT", 99, 90) };
        var fact = new NewsAnalysis.Fact("1", Hour, []);
        var report = NewsAnalysis.Calculate([fact], [], inputs, 0, Hour * 2, TestContext.Current.CancellationToken);
        var reaction = Assert.Single(report.Events).Reaction;
        Assert.Equal(new NewsAnalysis.Move(5, 50), reaction.After);
        Assert.Equal(new NewsAnalysis.Move(3, 30), reaction.Comparisons[0].Difference);
        Assert.Equal(new NewsAnalysis.Move(6, 60), reaction.Comparisons[1].Difference);
        Assert.Null(reaction.Comparisons[2].Difference);
        var mixed = NewsAnalysis.Calculate([fact, fact with { Key = "2" }], [], inputs, 0, Hour * 2 - 1, TestContext.Current.CancellationToken);
        Assert.All(mixed.Events, entry =>
        {
            Assert.True(entry.Mixed);
            Assert.Null(entry.Reaction.After);
        });
    }
}
