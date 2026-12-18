using Serilog;
using Serilog.Configuration;
using Serilog.Settings.Configuration;

namespace Simulator.WebApi.Extensions;

public static class LoggingExtensions
{
    private const string Sink = "Serilog:WriteTo:Research";
    private const string Args = Sink + ":Args:";

    internal static ResearchJournal AddResearchLogging(this WebApplicationBuilder builder, bool coordinator)
    {
        builder.Logging.ClearProviders();
        var source = builder.Configuration;
        var service = coordinator ? "coordinator" : "web";
        var level = source["RESEARCH_DEBUG"] == null ? source["Serilog:MinimumLevel"]
            : Flag(source, "RESEARCH_DEBUG") ? "Debug" : "Information";
        if (level is not ("Debug" or "Information"))
        {
            throw new InvalidSetting("Serilog:MinimumLevel", "допустимы Debug и Information");
        }

        var template = source[Args + "outputTemplate"];
        if (source[Sink + ":Name"] != nameof(DailyResearch) || string.IsNullOrWhiteSpace(template) ||
            template.AsSpan().ContainsAny('\r', '\n') || !template.Contains("{TraceId", StringComparison.Ordinal) ||
            !template.Contains("{OriginalTraceId", StringComparison.Ordinal) ||
            !template.Contains("{ResearchId", StringComparison.Ordinal) || !template.Contains("{Message", StringComparison.Ordinal))
        {
            throw new InvalidSetting(Sink, "проверьте имя приёмника и однострочный формат с идентификаторами");
        }

        // Передаём только проверенные параметры. Внешний файл не выбирает загружаемые сборки.
        var values = new Dictionary<string, string?>
        {
            ["Serilog:MinimumLevel"] = level,
            [Sink + ":Name"] = nameof(DailyResearch),
            [Args + "service"] = service,
            [Args + "directory"] = source.RequiredPath(Args + "directory", "RESEARCH_LOGS"),
            [Args + "outputTemplate"] = template,
            [Args + "jsonLines"] = Flag(source, source["RESEARCH_JSON"] == null ? Args + "jsonLines" : "RESEARCH_JSON").ToString(),
        };
        var settings = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var reader = new ConfigurationReaderOptions(typeof(LoggingExtensions).Assembly);
        var logger = new LoggerConfiguration().ReadFrom.Configuration(settings, reader)
            .Enrich.WithProperty("Service", service);
        var journal = new ResearchJournal(logger);
        journal.Write(Operation.LoggingConfigured, level: LogEventLevel.Debug);
        builder.Services.AddSingleton(journal);
        return journal;
    }

    public static LoggerConfiguration DailyResearch(this LoggerSinkConfiguration sinks,
        string directory, string service, string outputTemplate, bool jsonLines)
    {
        var logger = sinks.Sink(ResearchJournal.Daily(directory, service, Console.Out, outputTemplate));
        return jsonLines ? logger.WriteTo.Sink(new JsonOutput(directory)) : logger;
    }

    private static bool Flag(IConfiguration config, string key) =>
        bool.TryParse(config[key], out var result) ? result : throw new InvalidSetting(key, "ожидается true или false");
}
