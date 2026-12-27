namespace Simulator.Hosting.Extensions;

internal static class SettingsExtensions
{
    private const string Sink = "Serilog:WriteTo:Research";
    private const string Args = Sink + ":Args";

    internal static void CheckHostInputs(string[] args)
    {
        foreach (var key in new[] { "ASPNETCORE_ENVIRONMENT", "DOTNET_ENVIRONMENT" })
        {
            if (string.Equals(Environment.GetEnvironmentVariable(key), "secrets", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidSetting("Environment", "зарезервированное имя окружения");
            }
        }
        if (args.Any(argument => argument.TrimStart('-', '/').Split('=')[0].ToUpperInvariant()
            is "ENVIRONMENT" or "ASPNETCORE_ENVIRONMENT" or "DOTNET_ENVIRONMENT" or "BLS" or "FRED" ||
            argument.Contains("Password", StringComparison.OrdinalIgnoreCase) ||
            argument.Contains("Secret", StringComparison.OrdinalIgnoreCase) ||
            argument.Contains("Username", StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidSetting("Команда", "недопустимый источник настроек");
        }
    }

    internal static void ConfigureResearch(this IHostApplicationBuilder builder,
        Action<IServiceCollection, IConfiguration, IConfiguration> register)
    {
        var environment = new ConfigurationBuilder().AddEnvironmentVariables().Build();
        var root = (builder.Environment as Microsoft.AspNetCore.Hosting.IWebHostEnvironment)?.WebRootPath
            ?? Path.Combine(builder.Environment.ContentRootPath, "wwwroot");
        builder.Logging.ClearProviders();
        register(builder.Services, LoadSettings(environment, root), environment);
    }

    internal static IConfiguration LoadSettings(IConfiguration environment, string webRoot, string? defaults = null)
    {
        // Отдельные источники исследования не меняют настройки Kestrel.
        var settings = new ConfigurationManager();
        AddFile(defaults ?? Path.Combine(AppContext.BaseDirectory, "appsettings.json"), "appsettings.json");
        if (environment["RESEARCH_SETTINGS"] is { } path)
        {
            AddFile(path, "RESEARCH_SETTINGS");
        }
        if (environment.GetSection("Structure").Exists())
        {
            throw new InvalidSetting("Structure", "допустим только appsettings.json");
        }
        settings.AddConfiguration(environment);
        foreach (var forbidden in new[] { "Bls", "Fred", "Application:Username", "Application:Password",
            "Migrations:Username", "Migrations:Password", "Postgres:Password", "Postgres:Username",
            "News:Bls", "News:Fred", "BLS_API_KEY", "FRED_API_KEY" })
        {
            if (settings.GetSection(forbidden).Exists())
            {
                throw new InvalidSetting("Конфигурация", "недопустимый источник учётных данных");
            }
        }
        return settings;

        void AddFile(string file, string key)
        {
            try
            {
                var fullPath = Path.GetFullPath(file);
                if (Path.GetFileName(fullPath).Equals("appsettings.secrets.json", StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidSetting(key, "запрещённый источник");
                }
                if (key == "RESEARCH_SETTINGS")
                {
                    var relative = Path.GetRelativePath(webRoot, fullPath);
                    if (!Path.IsPathRooted(relative) && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                    {
                        throw new InvalidSetting(key, "файл должен находиться вне публичного каталога");
                    }
                }
                settings.AddJsonFile(fullPath, optional: false, reloadOnChange: false);
                if (key == "RESEARCH_SETTINGS" && ((IConfigurationRoot)settings).Providers.Last()
                    .GetChildKeys([], "Structure").Any())
                {
                    throw new InvalidSetting("Structure", "допустим только appsettings.json");
                }
            }
            catch (Exception error) when (error is IOException or InvalidDataException or FormatException
                or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                throw new InvalidSetting(key, "файл недоступен или содержит некорректный JSON");
            }
        }
    }

    internal static OptionsBuilder<T> StartupOptions<T>(this IServiceCollection services)
        where T : class
    {
        // ValidateOnStart и потребители используют один экземпляр без повторной привязки.
        services.AddSingleton(sp => sp.GetRequiredService<IOptionsMonitor<T>>().CurrentValue);
        return services.AddOptionsWithValidateOnStart<T>();
    }

    internal static void AddJournalOptions(this IServiceCollection services, IConfiguration settings,
        IConfiguration environment, string service)
    {
        var directoryKey = environment["RESEARCH_LOGS"] == null ? Args + ":directory" : "RESEARCH_LOGS";
        services.StartupOptions<JournalOptions>().Bind(settings.GetSection(Args))
            .Configure(o =>
            {
                o.Service = service;
                o.Level = environment["RESEARCH_DEBUG"] is { } debug
                    ? Flag(debug, "RESEARCH_DEBUG") ? LogEventLevel.Debug : LogEventLevel.Information
                    : settings["Serilog:MinimumLevel"] switch
                    {
                        "Information" => LogEventLevel.Information,
                        "Debug" => LogEventLevel.Debug,
                        _ => throw new InvalidSetting("Serilog:MinimumLevel", "допустимы Debug и Information"),
                    };
                o.DirectoryKey = directoryKey;
                o.Directory = environment["RESEARCH_LOGS"] ?? o.Directory;
                o.Json = environment["RESEARCH_JSON"] is { } json
                    ? Flag(json, "RESEARCH_JSON") : Flag(o.JsonLines, Args + ":jsonLines");
            })
            .Validate(o => ValidPath(o.Directory), directoryKey + " — нужен допустимый путь.")
            .Validate(o => settings[Sink + ":Name"] == nameof(LoggingExtensions.DailyResearch) &&
                LoggingExtensions.ValidTemplate(o.OutputTemplate), Sink + " — проверьте имя приёмника и формат.");
    }

    internal static bool Flag(string value, string key) =>
        bool.TryParse(value, out var result) ? result : throw new InvalidSetting(key, "ожидается true или false");

    internal static bool ValidPath(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.IndexOfAny(Path.GetInvalidPathChars()) < 0;

    // Для этих ключей принимаются только десятичные целые. При ошибке Validate сообщает ключ без значения.
    internal static int Number(string? value) => int.TryParse(value, out var number) ? number : 0;

    internal static TimeSpan Seconds(string? value)
    {
        var seconds = Number(value);
        return seconds is > 0 and <= int.MaxValue / 1000 ? TimeSpan.FromSeconds(seconds) : TimeSpan.Zero;
    }

    internal static bool Address(string value, string service, int? port = null) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" &&
        uri.UserInfo.Length == 0 && uri.PathAndQuery == "/" && uri.Fragment.Length == 0 &&
        (uri.IsLoopback || uri.IdnHost == service) && (!port.HasValue || uri.Port == port);
}
