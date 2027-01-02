using Simulator.Core.Indicators;
using Simulator.Core.Replay;
using Simulator.Core.Signals;
using Simulator.Application.Studies;
using Xunit;

namespace Simulator.Postgres.Tests;

public sealed class VelesTests
{
    [Fact]
    public void ArchiveKeepsOriginAndRejectsMissingRules()
    {
        var old = VelesSnapshot.Create("a", "AAA", [new("RSI", 2, 3, ["CLOSE"])], [], [new("SIMPLE", "count")]);
        var job = new Assignment(Guid.NewGuid(), new("a", "b", "c", "d", "e", "f"), SearchPhase.Done);
        var board = new SearchBoard([job]) { Catalog = old, CatalogKey = old.Fingerprint };
        var pinned = SearchBoard.Read(board.Encode()).Pin("a", "AAA");
        Assert.Equal(job.Id, Assert.Single(pinned.ArchivedJobs!));
        Assert.Equal(old.Fingerprint, pinned.Catalog!.Fingerprint);
        Assert.True(pinned.Catalog.ValidArchive("a", "AAA"));
        Assert.False(pinned.LocalRules!.ValidArchive("a", "AAA"));
        Assert.Null(SearchBoard.Read(pinned.Encode()).Pin("a", "AAA").Gap);
        Assert.Equal(100, pinned.LocalRules!.Rules.Single(r => r.Key == "RSI").Maximum);
        Assert.Equal(SearchBoard.MissingRules, (board with { Catalog = null }).Pin("a", "AAA").Gap);
        Assert.Equal(SearchBoard.MissingRules, (pinned with { Catalog = null }).Pin("a", "AAA").Gap);
        Assert.Equal(SearchBoard.MissingRules, (pinned with { CatalogKey = "damaged" }).Pin("a", "AAA").Gap);
        Assert.Null((pinned with { ArchivedJobs = [], Catalog = null }).Pin("a", "AAA").Gap);
        Assert.Equal(SearchBoard.MissingRules, (pinned with { LocalRules = old }).Pin("a", "AAA").Gap);
    }

    [Fact]
    public void RulesCheckBothSidesBeforeReservation()
    {
        var a = VelesSnapshot.Local("a", "AAA");
        StrategyTrial Candidate(int period, int interval = 15, ClosedValueKind kind = ClosedValueKind.RelativeStrengthIndex)
        {
            var condition = new SignalCondition(new(new(kind, interval) { Period = period }), SignalOperator.GreaterThan,
                new(new(ClosedValueKind.Constant) { Constant = 50 }));
            return new("A", "H1", 3, true, 10, 1, 0, 0.001m,
                new ReplayOptions(100, 1, 0, 0, 0.02), new(SignalScheduleMode.UnionCloses, new([[condition]])));
        }
        var original = a.Validate(Candidate(2));
        Assert.Equal(original, a.Validate(Candidate(100)));
        Assert.Throws<InvalidDataException>(() => a.Validate(Candidate(101)));
        Assert.Throws<InvalidDataException>(() => a.Validate(Candidate(1)));
        Assert.Throws<InvalidDataException>(() => a.Validate(Candidate(2, 0)));
        a.Validate(Candidate(0, 1, ClosedValueKind.Candle));
        Assert.Throws<InvalidDataException>(() => a.Validate(Candidate(0, 129601, ClosedValueKind.Candle)));
        foreach (var kind in new[] { ClosedValueKind.MoneyFlowIndex, ClosedValueKind.ExponentialMovingAverage })
        {
            a.Validate(Candidate(2, 1, kind));
            a.Validate(Candidate(100, 129600, kind));
            Assert.Throws<InvalidDataException>(() => a.Validate(Candidate(1, 15, kind)));
            Assert.Throws<InvalidDataException>(() => a.Validate(Candidate(101, 15, kind)));
        }
        Assert.Throws<InvalidDataException>(() => a.Validate(Candidate(2, 15, ClosedValueKind.Research)));
        var trial = Candidate(5);
        foreach (var mode in new[] { "CUSTOM", "SIGNAL" })
        {
            var snapshot = a with { Modes = a.Modes.Select(limit => limit.Field == mode + ".volume"
                ? limit with { Maximum = 60 } : limit).ToArray() };
            StrategyTrial WithWeights(double x, double y) => trial with
            {
                Options = trial.Options with { Grid = new([0, 0.1], [x, y], mode) },
                Signals = trial.Signals with { Add = mode == "SIGNAL" ? trial.Signals.Entry : null },
            };
            snapshot.Validate(WithWeights(0.4, 0.6));
            Assert.Throws<InvalidDataException>(() => snapshot.Validate(WithWeights(0.1, 0.4)));
            Assert.Throws<InvalidDataException>(() => snapshot.Validate(WithWeights(0.2, 0.8)));
            Assert.Throws<InvalidDataException>(() => snapshot.Validate(WithWeights(0.5, 0.5000000000000001)));
        }
        var percent = new VelesLimit("profit.SINGLE", "percent", Maximum: 2);
        Assert.Throws<InvalidDataException>(() => (percent with { Unit = "unknown" }).Check(0.01));
        var bounded = a with { Modes = [a.Modes[0], percent, a.Modes[2]] };
        Assert.NotEqual(original, bounded.Validate(trial));
        Assert.Throws<InvalidDataException>(() => bounded.Validate(trial.Neighbours().Last().Variant));
        Assert.Throws<InvalidDataException>(() => a.Validate(trial with { Signals = trial.Signals with { Add = trial.Signals.Entry } }));
        Assert.Throws<InvalidDataException>(() => a.Validate(trial with { Signals = trial.Signals with { Stop = trial.Signals.Entry } }));
        Assert.Throws<InvalidDataException>(() => a.Validate(trial with { Signals = trial.Signals with { Entry = new([[]]) } }));
        Assert.Throws<InvalidDataException>(() => a.Validate(trial with { Signals = trial.Signals with { Mode = SignalScheduleMode.LegacyTriggerOnly } }));
        Assert.Equal(original, (a with { Signals = ["OTHER"] }).Validate(trial));
    }

    [Fact]
    public void EffectiveParametersAndInactiveStructureAreCanonical()
    {
        var start = DateTimeOffset.UnixEpoch;
        var form = new Simulator.Contracts.Studies.Conditions("ATOMUSDT", "LONG", start, start.AddHours(1), 100, 10000, 1, 0, 1, 10, 20);
        var scenario = new Scenario("synthetic", "v1", form.Symbol, form.Side, start, form.End, form.Capital,
            0.0001m, 0.0002m, 0.0001m, 0, 0, 0, 0, 1, 0.001m, 0.1m, 0.005m, 0.1m, 0.2m, 0.3m, 0.4m, 0, false, null, null);
        var options = new ReplayOptions(100, 1, 0, 0, 0.04, Exit: "partial")
        {
            PartialExit = new([new(0.01, 0.5), new(0.03, 0.5)]),
        };
        var trial = new StrategyTrial("a", "H1", 7, true, 12, 3, 0, 0.001m, options, new(SignalScheduleMode.UnionCloses, new([])));
        var baseline = trial.Normalize(form, scenario);
        Assert.Equal(baseline, (trial with { Filter = false, Scale = "H4", Period = 23, Window = 3 }).Normalize(form, scenario));
        Assert.Collection(baseline.Neighbours(),
            n => Assert.Equal(0.009, n.Variant.Options.PartialExit!.Takes[0].Offset, 15),
            n => Assert.Equal(0.011, n.Variant.Options.PartialExit!.Takes[0].Offset, 15));
        var signal = (trial with { Options = options with { Exit = "signal", PartialExit = null, SignalTakeThreshold = 0.02 } })
            .Normalize(form, scenario);
        Assert.Collection(signal.Neighbours(),
            n => Assert.Equal(0.019, n.Variant.Options.SignalTakeThreshold!.Value, 15),
            n => Assert.Equal(0.021, n.Variant.Options.SignalTakeThreshold!.Value, 15));
        Assert.Equal(0.01, baseline.Options.PartialExit!.Takes[0].Offset);
    }
}
