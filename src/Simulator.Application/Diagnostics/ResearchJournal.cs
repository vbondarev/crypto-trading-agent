using System.Diagnostics;
using OpenTelemetry;
using OpenTelemetry.Trace;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace Simulator.Application.Diagnostics;

internal sealed partial class ResearchJournal : IDisposable
{
    private const string Source = "Simulator.Research";
    private readonly ActivitySource activities = new(Source);
    private readonly TracerProvider provider;
    private readonly Logger logger;
    private readonly TimeProvider clock;

    public ResearchJournal(LoggerConfiguration config, TimeProvider? clock = null)
    {
        this.clock = clock ?? TimeProvider.System;
        logger = config.CreateLogger();
        provider = Sdk.CreateTracerProviderBuilder().AddSource(Source).Build();
    }

    public static ILogEventSink Daily(string directory, string service, TextWriter console, string template) =>
        new DailyOutput(directory, service, console, template);

    public Activity Begin(Operation operation, bool root = false)
    {
        // На публичной границе начинаем независимую трассировку даже при входящем traceparent.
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
        Studies.CoordinatorStatus? coordinatorStatus = null, CandleProgress? candles = null, long? resident = null, long? cutoff = null, long? budget = null)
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
        if (candles is { } page)
        {
            properties["InstrumentRole"] = page.Role;
            properties["Minutes"] = page.Minutes;
            properties["ExpectedBars"] = page.Expected;
            properties["CoveredBars"] = page.Covered;
        }
        var template = candles.HasValue ? CandleTemplate : Template;
        if (cutoff.HasValue)
        {
            properties["ResidentBlocks"] = resident;
            properties["ClosedThroughUtcMs"] = cutoff;
            template = SeriesTemplate;
        }
        if (budget.HasValue)
        {
            properties["BudgetBytes"] = budget;
            template = BudgetTemplate;
        }
        var entry = new LogEvent(clock.GetUtcNow(), level, null, template,
            properties.Select(pair => new LogEventProperty(pair.Key, new ScalarValue(pair.Value))),
            span?.TraceId ?? default, span?.SpanId ?? default);
        logger.Write(entry);
    }

    private static readonly MessageTemplate Template = new Serilog.Parsing.MessageTemplateParser().Parse("{Operation:l}");
    private static readonly MessageTemplate CandleTemplate = new Serilog.Parsing.MessageTemplateParser().Parse(
        "{Operation:l} InstrumentRole={InstrumentRole:l} Minutes={Minutes} ExpectedBars={ExpectedBars} CoveredBars={CoveredBars}");

    private static readonly MessageTemplate SeriesTemplate = new Serilog.Parsing.MessageTemplateParser().Parse(
        CandleTemplate.Text + " ResidentBlocks={ResidentBlocks} ClosedThroughUtcMs={ClosedThroughUtcMs}");
    private static readonly MessageTemplate BudgetTemplate = new Serilog.Parsing.MessageTemplateParser().Parse(
        "{Operation:l} BudgetBytes={BudgetBytes}");

    private static string? Identifier(string? value) =>
        Guid.TryParseExact(value, "N", out var guid) && value!.Length == 32 && guid != Guid.Empty ? guid.ToString("N") : null;

    public void Dispose()
    {
        logger.Dispose();
        activities.Dispose();
        provider.Dispose();
    }
}
