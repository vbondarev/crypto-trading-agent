using Serilog;
using Serilog.Configuration;
using Serilog.Settings.Configuration;

namespace Simulator.WebApi.Extensions;

public static class LoggingExtensions
{
    private const string Sink = "Serilog:WriteTo:Research";
    private const string Args = Sink + ":Args:";

    internal static ResearchJournal AddResearchLogging(this WebApplicationBuilder builder, IConfiguration source, bool coordinator)
    {
        builder.Logging.ClearProviders();
        var service = coordinator ? "coordinator" : "web";
        var level = source["RESEARCH_DEBUG"] == null ? source["Serilog:MinimumLevel"]
            : Flag(source, "RESEARCH_DEBUG") ? "Debug" : "Information";
        if (level is not ("Debug" or "Information"))
        {
            throw new InvalidSetting("Serilog:MinimumLevel", "допустимы Debug и Information");
        }

        var template = source[Args + "outputTemplate"];
        if (source[Sink + ":Name"] != nameof(DailyResearch) || !ValidTemplate(template))
        {
            throw new InvalidSetting(Sink, "проверьте имя приёмника и однострочный формат с идентификаторами");
        }

        var directory = source.RequiredPath(Args + "directory", "RESEARCH_LOGS");
        var jsonLines = Flag(source, source["RESEARCH_JSON"] == null ? Args + "jsonLines" : "RESEARCH_JSON");
        CheckDestination(directory, service, jsonLines, source["RESEARCH_LOGS"] == null ? Args + "directory" : "RESEARCH_LOGS");

        // Передаём только проверенные параметры. Внешний файл не выбирает загружаемые сборки.
        var values = new Dictionary<string, string?>
        {
            ["Serilog:MinimumLevel"] = level,
            [Sink + ":Name"] = nameof(DailyResearch),
            [Args + "service"] = service,
            [Args + "directory"] = directory,
            [Args + "outputTemplate"] = template,
            [Args + "jsonLines"] = jsonLines.ToString(),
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

    private static bool ValidTemplate(string? template)
    {
        if (string.IsNullOrWhiteSpace(template) || template.Any(char.IsControl))
        {
            return false;
        }

        var tokens = new Serilog.Parsing.MessageTemplateParser().Parse(template).Tokens
            .OfType<Serilog.Parsing.PropertyToken>().Select(token => token.PropertyName).ToHashSet(StringComparer.Ordinal);
        return !tokens.Contains("NewLine") && tokens.IsSupersetOf(["TraceId", "OriginalTraceId", "ResearchId", "Message"]);
    }

    private static void CheckDestination(string directory, string service, bool jsonLines, string key)
    {
        try
        {
            Directory.CreateDirectory(directory);
            var zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Moscow");
            var day = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            CheckFile(Path.Combine(directory, $"{service}-{day}.log"));
            if (jsonLines)
            {
                CheckFile(Path.Combine(directory, "events.jsonl"));
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new InvalidSetting(key, "нет доступа для записи журнала");
        }

        static void CheckFile(string path)
        {
            using var stream = File.Open(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
        }
    }

    private static bool Flag(IConfiguration config, string key) =>
        bool.TryParse(config[key], out var result) ? result : throw new InvalidSetting(key, "ожидается true или false");
}
