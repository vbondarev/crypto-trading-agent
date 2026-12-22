using Serilog;
using Serilog.Configuration;

namespace Simulator.WebApi.Extensions;

public static class LoggingExtensions
{
    internal static IServiceCollection AddResearchLogging(this IServiceCollection services) =>
        services.AddSingleton(sp =>
        {
            var options = sp.GetRequiredService<IOptions<JournalOptions>>().Value;
            CheckDestination(options.Directory, options.Service, options.Json, options.DirectoryKey);
            var logger = new LoggerConfiguration().MinimumLevel.Is(options.Level)
                .WriteTo.DailyResearch(options.Directory, options.Service, options.OutputTemplate, options.Json)
                .Enrich.WithProperty("Service", options.Service);
            var journal = new ResearchJournal(logger);
            journal.Write(Operation.LoggingConfigured, level: LogEventLevel.Debug);
            return journal;
        });

    public static LoggerConfiguration DailyResearch(this LoggerSinkConfiguration sinks,
        string directory, string service, string outputTemplate, bool jsonLines)
    {
        var logger = sinks.Sink(ResearchJournal.Daily(directory, service, Console.Out, outputTemplate));
        return jsonLines ? logger.WriteTo.Sink(new JsonOutput(directory)) : logger;
    }

    internal static bool ValidTemplate(string? template)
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
}
