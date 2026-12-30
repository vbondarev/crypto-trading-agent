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
        var a = VelesCatalog.Parse("a", "AAA", server.Catalog());
        Trial Candidate(int period, int interval = 15, ClosedValueKind kind = ClosedValueKind.RelativeStrengthIndex)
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
        Assert.Throws<InvalidDataException>(() => a.Validate(trial with { Signals = trial.Signals with { Entry = new([[]]) } }));
        Assert.Throws<InvalidDataException>(() => a.Validate(trial with { Signals = trial.Signals with { Mode = SignalScheduleMode.LegacyTriggerOnly } }));
        Assert.Equal(original, (a with { Signals = ["OTHER"] }).Validate(trial));
        server.Max = 30;
        Assert.NotEqual(original, VelesCatalog.Parse("b", "AAA", server.Catalog()).Validate(trial));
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
    public void SnapshotSurvivesRestartAndRejectsTampering()
    {
        using var server = new ControlledVeles();
        var catalog = VelesCatalog.Parse("a", "ATOMUSDT", server.Catalog());
        var board = new SearchBoard([]) { Catalog = catalog };
        server.Max = 30;
        var next = VelesCatalog.Parse("b", "ATOMUSDT", server.Catalog());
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
