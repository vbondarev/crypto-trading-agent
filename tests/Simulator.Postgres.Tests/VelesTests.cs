using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Simulator.Core.Indicators;
using Simulator.Core.Replay;
using Simulator.Core.Signals;
using Simulator.Hosting.Integrations;
using Simulator.Application.Studies;
using Simulator.WebApi.Integrations;
using Xunit;

namespace Simulator.Postgres.Tests;

public sealed class VelesTests
{
    [Fact]
    public void ComparisonRejectsExpiredOrDifferentPeer()
    {
        using var key = ECDsa.Create();
        var request = new CertificateRequest("CN=synthetic", key, HashAlgorithmName.SHA256);
        var now = DateTime.UtcNow;
        using var cert = request.CreateSelfSigned(now.AddMinutes(-5), now.AddMinutes(5));
        var pin = cert.GetCertHashString(HashAlgorithmName.SHA256);
        Assert.True(ObservationChannel.Matches(cert, pin, now));
        Assert.False(ObservationChannel.Matches(null, pin, now));
        Assert.False(ObservationChannel.Matches(cert, "another", now));
        Assert.False(ObservationChannel.Matches(cert, pin, now.AddMinutes(6)));
    }

    [Fact]
    public void RulesCheckBothSidesBeforeReservation()
    {
        using var server = new ControlledVeles();
        var a = VelesCatalog.Parse("a", "AAA", server.Catalog(), ControlledVeles.Modes);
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
        Assert.Throws<InvalidDataException>(() => a.Validate(Candidate(2, 15, ClosedValueKind.MoneyFlowIndex)));
        Assert.Throws<InvalidDataException>(() => a.Validate(Candidate(2, 15, ClosedValueKind.Research)));
        var trial = Candidate(5);
        foreach (var mode in new[] { "CUSTOM", "SIGNAL" })
        {
            var snapshot = a with { Modes = [.. a.Modes, new(mode, "count", true),
                new(mode + ".indent", "percent"), new(mode + ".volume", "percent", Maximum: 60)] };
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
        var percent = VelesModes.Numeric(JsonSerializer.SerializeToElement(new { type = "number", maximum = 2 }),
            "profit.SINGLE", "percent");
        Assert.NotNull(percent);
        Assert.Null(VelesModes.Numeric(JsonSerializer.SerializeToElement(new { type = "string" }), "profit.SINGLE", "percent"));
        Assert.Null(VelesModes.Numeric(JsonSerializer.SerializeToElement(new { type = "number", unit = "fraction" }),
            "profit.SINGLE", "percent"));
        var bounded = a with { Modes = [a.Modes[0], percent, a.Modes[2]] };
        Assert.NotEqual(original, bounded.Validate(trial));
        Assert.Throws<InvalidDataException>(() => bounded.Validate(trial.Neighbours().Last().Variant));
        Assert.Throws<InvalidDataException>(() => a.Validate(trial with { Signals = trial.Signals with { Add = trial.Signals.Entry } }));
        Assert.Throws<InvalidDataException>(() => a.Validate(trial with { Signals = trial.Signals with { Stop = trial.Signals.Entry } }));
        Assert.Throws<InvalidDataException>(() => a.Validate(trial with { Signals = trial.Signals with { Entry = new([[]]) } }));
        Assert.Throws<InvalidDataException>(() => a.Validate(trial with { Signals = trial.Signals with { Mode = SignalScheduleMode.LegacyTriggerOnly } }));
        Assert.Equal(original, (a with { Signals = ["OTHER"] }).Validate(trial));
        server.Max = 30;
        Assert.NotEqual(original, VelesCatalog.Parse("b", "AAA", server.Catalog(), ControlledVeles.Modes).Validate(trial));
    }

    [Fact]
    public async Task ReadsOnlyWhitelistedQueries()
    {
        var token = TestContext.Current.CancellationToken;
        using var server = new ControlledVeles();
        using var client = new HttpClient(server) { BaseAddress = new Uri("https://example.invalid/") };
        var allowed = true;
        var mcp = new VelesMcp(client, _ => allowed ? Task.CompletedTask : throw new UnauthorizedAccessException());
        await mcp.Open(token);
        foreach (var query in new VelesQuery[] { new("signals"), new("bot", 42), new("test", 42),
            new("group", Group: Guid.NewGuid()), new("archive"), new("presets"), new("templates"),
            new("conditions"), new("preset", 42), new("exchanges"), new("tests"), new("tests", Page: 1) })
        {
            var result = VelesObservation.Create(query, await mcp.Read(query, token));
            Assert.DoesNotContain("PRIVATE", result.Data.ToJsonString());
            Assert.DoesNotContain("999", result.Data.ToJsonString());
        }
        await Assert.ThrowsAsync<NotSupportedException>(() => mcp.Read(new("start_bot"), token));
        allowed = false;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => mcp.Read(new("signals"), token));
        Assert.Equal(12, server.Calls);
        allowed = true;
        server.OnCall = () => allowed = false;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => mcp.Read(new("signals"), token));
        Assert.Equal(13, server.Calls);
        allowed = true;
        server.Denied = true;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => mcp.Read(new("signals"), token));
    }

    [Fact]
    public async Task PartialToolsAreNotAnEmptyCatalog()
    {
        using var server = new ControlledVeles { Loop = true };
        using var client = new HttpClient(server) { BaseAddress = new Uri("https://example.invalid/") };
        var mcp = new VelesMcp(client, _ => Task.CompletedTask);
        await Assert.ThrowsAsync<InvalidDataException>(() => mcp.Open(TestContext.Current.CancellationToken));
        Assert.Equal(0, server.Calls);
    }

    [Fact]
    public void NestedResultsAndUnverifiedPagesAreNotEvidence()
    {
        static JsonElement Json(object input) => JsonSerializer.SerializeToElement(input);
        var running = VelesObservation.Create(new("test", 42),
            Json(new { id = 42, status = "RUNNING", data = new { netProfit = 881177, status = "FINISHED" } }));
        Assert.DoesNotContain("881177", running.Data.ToJsonString());
        Assert.Throws<InvalidDataException>(() => VelesObservation.Create(new("bot", 42), Json(new { leverage = 2 })));
        Assert.Throws<InvalidDataException>(() => VelesObservation.Create(new("archive"), Json(new { page = 0, totalPages = 2 })));
        Assert.Throws<InvalidDataException>(() => VelesObservation.Create(new("tests", Page: 2), Json(new { page = 1, items = new[] { 1 } })));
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

    [Fact]
    public void SnapshotSurvivesRestartAndRejectsTampering()
    {
        using var server = new ControlledVeles();
        var catalog = VelesCatalog.Parse("a", "ATOMUSDT", server.Catalog(), ControlledVeles.Modes);
        var board = new SearchBoard([]) { Catalog = catalog };
        server.Max = 30;
        var next = VelesCatalog.Parse("b", "ATOMUSDT", server.Catalog(), ControlledVeles.Modes);
        var original = SearchBoard.Read(board.Encode()).Catalog!;
        Assert.True(original.Valid("a", "ATOMUSDT"));
        Assert.False(original.Valid("b", "ATOMUSDT"));
        Assert.Equal(100, original.Rules[1].Maximum);
        Assert.Equal(30, next.Rules[1].Maximum);
        original.Rules[1] = next.Rules[1];
        Assert.False(original.Valid("a", "ATOMUSDT"));
        Assert.Throws<InvalidDataException>(() => VelesObservation.Create(new("archive"), JsonSerializer.SerializeToElement(new { })));
        Assert.Contains("пустой", VelesObservation.Create(new("archive"), JsonSerializer.SerializeToElement(Array.Empty<int>())).Coverage);
    }
}
