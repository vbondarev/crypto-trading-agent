using System.Diagnostics;
using System.Globalization;
using OpenTelemetry;
using OpenTelemetry.Trace;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Serilog.Formatting.Display;

namespace Simulator.Application.Diagnostics;

internal sealed class ResearchJournal : IDisposable
{
    private const string Source = "Simulator.Research";
    private readonly ActivitySource activities = new(Source);
    private readonly TracerProvider provider;
    private readonly Logger logger;
    private readonly TimeProvider clock;

    public ResearchJournal(bool coordinator, string directory, bool debug = false, TimeProvider? clock = null,
        TextWriter? console = null, ILogEventSink? additional = null)
    {
        this.clock = clock ?? TimeProvider.System;
        provider = Sdk.CreateTracerProviderBuilder().AddSource(Source).Build();
        var service = coordinator ? "coordinator" : "web";
        var config = new LoggerConfiguration()
            .MinimumLevel.Is(debug ? LogEventLevel.Debug : LogEventLevel.Information)
            .Enrich.WithProperty("Service", service)
            .WriteTo.Sink(new DailyOutput(directory, service, console ?? Console.Out));
        if (additional != null)
        {
            config.WriteTo.Sink(additional);
        }

        logger = config.CreateLogger();
    }

    public Activity Begin(Operation operation, bool root = false)
    {
        // Create an independent root at the public boundary, even with an inbound traceparent.
        if (root)
        {
            Activity.Current = null;
        }

        var span = activities.StartActivity(operation.ToString());
        return span ?? throw new InvalidOperationException("Research tracing unavailable");
    }

    public void Write(Operation operation, Studies.Research? run = null, LogEventLevel level = LogEventLevel.Information,
        string? original = null, string? id = null, long? version = null, string? method = null,
        string? route = null, int? status = null, long? elapsed = null, Exception? error = null,
        Studies.CoordinatorStatus? coordinatorStatus = null)
    {
        if (!logger.IsEnabled(level))
        {
            return;
        }

        var span = Activity.Current;
        var trace = span?.TraceId.ToString();
        var research = Identifier(run?.Id ?? id);
        var origin = Identifier(run?.OriginalTraceId ?? original) ?? research ?? trace;
        var failure = error switch
        {
            null => null,
            HttpRequestException => "Transport",
            OperationCanceledException => "Interrupted",
            IOException => "Storage",
            System.Text.Json.JsonException => "Protocol",
            _ => "Unexpected",
        };
        var properties = new Dictionary<string, object?>
        {
            ["OriginalTraceId"] = origin,
            ["ResearchId"] = research,
            ["ParentSpanId"] = span?.ParentSpanId == default(ActivitySpanId) ? null : span?.ParentSpanId.ToString(),
            ["Operation"] = operation.ToString(),
            ["Version"] = version ?? run?.Version,
            ["Generation"] = run?.Generation,
            ["State"] = run?.State.ToString(),
            ["CoordinatorStatus"] = coordinatorStatus?.ToString(),
            ["Method"] = method is "GET" or "POST" or "DELETE" ? method : null,
            ["Route"] = route is "api/v1/research" or "api/v1/research/{id}" or "api/v1/research/{id}/cancel"
                or "api/v1/research/{id}/received" or "sessions/{id}/{generation:int}/{session}"
                or "/mcp/{id}/{generation:int}/{session}" ? route : null,
            ["Status"] = status,
            ["ElapsedMs"] = elapsed,
            ["Failure"] = failure,
        };
        var entry = new LogEvent(clock.GetUtcNow(), level, null, Template,
            properties.Select(pair => new LogEventProperty(pair.Key, new ScalarValue(pair.Value))),
            span?.TraceId ?? default, span?.SpanId ?? default);
        logger.Write(entry);
    }

    private static readonly MessageTemplate Template = new Serilog.Parsing.MessageTemplateParser().Parse("{Operation:l}");

    private static string? Identifier(string? value) =>
        Guid.TryParseExact(value, "N", out var guid) && value!.Length == 32 && guid != Guid.Empty ? guid.ToString("N") : null;

    public void Dispose()
    {
        logger.Dispose();
        activities.Dispose();
        provider.Dispose();
    }

    private sealed class DailyOutput(string directory, string service, TextWriter console) : ILogEventSink
    {
        private static readonly TimeZoneInfo Moscow = TimeZoneInfo.FindSystemTimeZoneById("Europe/Moscow");
        private readonly Lock gate = new();
        private readonly MessageTemplateTextFormatter formatter = new(
            "{Timestamp:O} {Level} {Service:l} OriginalTraceId={OriginalTraceId:l} ResearchId={ResearchId:l} " +
            "TraceId={TraceId:l} SpanId={SpanId:l} ParentSpanId={ParentSpanId:l} {Message:lj} " +
            "Version={Version} Generation={Generation} State={State:l} Method={Method:l} Route={Route:l} " +
            "Status={Status} ElapsedMs={ElapsedMs} Failure={Failure:l} CoordinatorStatus={CoordinatorStatus:l}", CultureInfo.InvariantCulture);

        public void Emit(LogEvent logEvent)
        {
            using var text = new StringWriter(CultureInfo.InvariantCulture);
            formatter.Format(logEvent, text);
            var line = text.ToString();
            var day = TimeZoneInfo.ConvertTime(logEvent.Timestamp, Moscow).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            lock (gate)
            {
                console.WriteLine(line);
                Directory.CreateDirectory(directory);
                File.AppendAllText(Path.Combine(directory, $"{service}-{day}.log"), line + Environment.NewLine);
            }
        }
    }
}
