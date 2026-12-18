using Serilog;
using Serilog.Core;
using Serilog.Events;
using Simulator.Application.Diagnostics;
using Xunit;

namespace Simulator.Core.Tests.Application;

public sealed partial class JournalTests : IDisposable
{
    private readonly string directory = Directory.CreateTempSubdirectory().FullName;
    private readonly Clock clock = new();
    private readonly Capture capture = new();

    private ResearchJournal Create(bool coordinator, string path, bool debug, TimeProvider time, TextWriter output,
        ILogEventSink? additional = null)
    {
        var service = coordinator ? "coordinator" : "web";
        var config = new LoggerConfiguration()
            .MinimumLevel.Is(debug ? LogEventLevel.Debug : LogEventLevel.Information)
            .Enrich.WithProperty("Service", service)
            .WriteTo.Sink(ResearchJournal.Daily(path, service, output, "{Timestamp:O} {Level} {Service:l} OriginalTraceId={OriginalTraceId:l} ResearchId={ResearchId:l} TraceId={TraceId:l} SpanId={SpanId:l} ParentSpanId={ParentSpanId:l} {Message:lj} Version={Version} Generation={Generation} State={State:l} Method={Method:l} Route={Route:l} Status={Status} ElapsedMs={ElapsedMs} Failure={Failure:l} CoordinatorStatus={CoordinatorStatus:l}"));
        if (additional != null)
        {
            config.WriteTo.Sink(additional);
        }

        return new ResearchJournal(config, time);
    }

    [Theory]
    [InlineData(true, "coordinator")]
    [InlineData(false, "web")]
    public void RotationRestartAndRedaction(bool coordinator, string name)
    {
        const string secret = "PRIVATE-MARKER\r\nforged";
        using var output = new StringWriter();
        using (var journal = Create(coordinator, directory, false, clock, output, capture))
        {
            using var scope = journal.Begin(Operation.RequestReceived);
            journal.Write(Operation.RequestReceived, method: "POST", route: "api/v1/research");
            Assert.Contains($" TraceId={scope.TraceId} SpanId={scope.SpanId} ", output.ToString());
            Assert.Equal(scope.TraceId, capture.Events.Single().TraceId);
            journal.Write(Operation.Poll, level: LogEventLevel.Debug);
            journal.Write(Operation.Retry, level: LogEventLevel.Warning, error: new HttpRequestException(secret));
            journal.Write(Operation.Failed, level: LogEventLevel.Error, method: secret, id: secret, route: secret,
                original: secret, error: new InvalidOperationException(secret));
            clock.Now = clock.Now.AddSeconds(1);
            journal.Write(Operation.Recovery);
        }

        using (var restart = Create(coordinator, directory, true, clock, output))
        {
            restart.Write(Operation.Poll, level: LogEventLevel.Debug);
            restart.Write(Operation.ServiceFailed, level: LogEventLevel.Fatal);
        }

        var first = File.ReadAllLines(Path.Combine(directory, name + "-2026-01-01.log"));
        var second = File.ReadAllLines(Path.Combine(directory, name + "-2026-01-02.log"));
        Assert.Equal(3, first.Length);
        Assert.Equal(3, second.Length);
        Assert.Contains("Recovery", second[0]);
        Assert.Contains("Debug", second[1]);
        Assert.Contains("Fatal", second[2]);
        Assert.Equal(first.Concat(second), output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
        Assert.DoesNotContain("PRIVATE-MARKER", output.ToString());
        Assert.DoesNotContain("\u001b", output.ToString(), StringComparison.Ordinal);
        Assert.Equal([LogEventLevel.Information, LogEventLevel.Warning, LogEventLevel.Error, LogEventLevel.Information],
            capture.Events.Select(e => e.Level));
        Assert.All(capture.Events, e =>
        {
            Assert.Null(e.Exception);
            Assert.DoesNotContain("PRIVATE-MARKER", e.MessageTemplate.Text);
            Assert.All(e.Properties.Values, value => Assert.DoesNotContain("PRIVATE-MARKER", value.ToString()));
            Assert.Equal(name, Assert.IsType<ScalarValue>(e.Properties["Service"]).Value);
        });
    }

    public void Dispose() => Directory.Delete(directory, true);
}
