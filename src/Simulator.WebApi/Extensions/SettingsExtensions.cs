using Npgsql;

namespace Simulator.WebApi.Extensions;

internal static class SettingsExtensions
{
    private const string Sink = "Serilog:WriteTo:Research";
    private const string Args = Sink + ":Args";

    internal static async Task<string?> AddResearchSettingsAsync(this WebApplicationBuilder builder, string[] args,
        CancellationToken token = default)
    {
        var environment = new ConfigurationBuilder().AddEnvironmentVariables().Build();
        var root = builder.Environment.WebRootPath ?? Path.Combine(builder.Environment.ContentRootPath, "wwwroot");
        var settings = LoadSettings(environment, root);
        builder.Logging.ClearProviders();
        builder.Services.AddResearchOptions(settings, environment, args);
        if (args is ["coordinator"])
        {
            return null;
        }

        // Подключение нужно до сборки контейнера. Асинхронное чтение не выполняется в фабрике DI.
        var database = settings.GetRequiredSection("Postgres").Get<PostgresOptions>()!;
        return await database.ConnectionAsync(args is ["migrate"], token);
    }

    internal static IConfigurationRoot LoadSettings(IConfiguration environment, string webRoot)
    {
        // Настройки приложения не участвуют в конфигурации Kestrel и хоста.
        var sources = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.json"), optional: false, reloadOnChange: false);
        var path = environment["RESEARCH_SETTINGS"];
        try
        {
            if (path != null)
            {
                var fullPath = Path.GetFullPath(path);
                var relative = Path.GetRelativePath(webRoot, fullPath);
                if (!Path.IsPathRooted(relative) && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                {
                    throw new InvalidSetting("RESEARCH_SETTINGS", "файл должен находиться вне публичного каталога");
                }
                sources.AddJsonFile(fullPath, optional: false, reloadOnChange: false);
            }
            return sources.AddConfiguration(environment).Build();
        }
        catch (Exception error) when (path != null && error is not InvalidSetting)
        {
            throw new InvalidSetting("RESEARCH_SETTINGS", "файл недоступен или содержит некорректный JSON");
        }
    }

    internal static void AddResearchOptions(this IServiceCollection services, IConfiguration settings,
        IConfiguration environment, string[] args)
    {
        if (args is ["migrate"])
        {
            return;
        }

        var coordinator = args is ["coordinator"];
        var simulated = environment["CODEX_SIMULATION"] == "1";
        services.AddOptions<JournalOptions>().Bind(settings.GetSection(Args)).PostConfigure(options =>
        {
            options.Service = coordinator ? "coordinator" : "web";
            options.Level = environment["RESEARCH_DEBUG"] is { } debug
                ? Flag(debug, "RESEARCH_DEBUG") ? LogEventLevel.Debug : LogEventLevel.Information
                : settings["Serilog:MinimumLevel"] switch
                {
                    "Information" => LogEventLevel.Information,
                    "Debug" => LogEventLevel.Debug,
                    _ => throw new InvalidSetting("Serilog:MinimumLevel", "допустимы Debug и Information"),
                };
            if (settings[Sink + ":Name"] != nameof(LoggingExtensions.DailyResearch) ||
                !LoggingExtensions.ValidTemplate(options.OutputTemplate))
            {
                throw new InvalidSetting(Sink, "проверьте имя приёмника и однострочный формат с идентификаторами");
            }
            options.DirectoryKey = environment["RESEARCH_LOGS"] == null ? Args + ":directory" : "RESEARCH_LOGS";
            options.Directory = RequiredPath(environment["RESEARCH_LOGS"] ?? options.Directory, options.DirectoryKey);
            options.Json = environment["RESEARCH_JSON"] is { } json
                ? Flag(json, "RESEARCH_JSON") : Flag(options.JsonLines, Args + ":jsonLines");
        });

        if (coordinator)
        {
            services.AddOptions<CodexOptions>().Bind(settings.GetSection("Codex")).PostConfigure(options =>
            {
                options.Home = environment["CODEX_HOME"];
                options.Simulated = simulated;
                if (!simulated && string.IsNullOrWhiteSpace(options.Home))
                {
                    throw new InvalidSetting("CODEX_HOME", "требуется каталог для сеанса Codex");
                }
                options.Endpoint = Address(options.McpAddress, "Codex:McpAddress", 8081);
                options.Interrupt = Interval(options.InterruptSeconds, "Codex:InterruptSeconds");
                options.Completion = Interval(options.CompletionSeconds, "Codex:CompletionSeconds");
            });
            return;
        }

        var import = args is ["import"];
        services.AddOptions<StorageOptions>().Bind(settings.GetSection("Storage")).PostConfigure(options =>
        {
            options.Directory = StoragePath(options.Directory, "Storage:Directory", "RESEARCH_HOME");
            options.Bundle = import ? null : StoragePath(options.Bundle, "Storage:Bundle", "BUNDLE");
            options.Archive = import ? null : StoragePath(options.Archive, "Storage:Archive", "ARCHIVE");
            options.PostgresSpacePath = environment["POSTGRES_SPACE_PATH"];
            options.Simulated = simulated;
        });

        if (import)
        {
            return;
        }
        services.AddOptions<CoordinatorOptions>().Bind(settings.GetSection("Coordinator")).PostConfigure(options =>
        {
            options.Endpoint = Address(options.Address, "Coordinator:Address");
            options.Timeout = Interval(options.TimeoutSeconds, "Coordinator:TimeoutSeconds");
        });
        services.AddOptions<ResearchWorkerOptions>().Bind(settings.GetSection("ResearchWorker")).PostConfigure(options =>
            options.Poll = Interval(options.PollMilliseconds, "ResearchWorker:PollMilliseconds", 1));
        services.AddOptions<CandleCacheOptions>().Bind(settings.GetSection("CandleCache")).PostConfigure(options =>
            options.InContainer = environment["DOTNET_RUNNING_IN_CONTAINER"] == "true");

        string StoragePath(string? configured, string key, string alias) =>
            environment[alias] is { } value ? RequiredPath(value, alias) : RequiredPath(configured, key);
    }

    // Импорт не запускает хост. Во всех режимах проверяем тот же экземпляр IOptions, который получат сервисы.
    internal static void ValidateResearchSettings(this IServiceProvider services, string[] args)
    {
        if (args is ["coordinator"])
        {
            _ = services.GetRequiredService<IOptions<CodexOptions>>().Value;
            return;
        }

        _ = services.GetRequiredService<IOptions<StorageOptions>>().Value;
        if (args is not ["import"])
        {
            _ = services.GetRequiredService<IOptions<CoordinatorOptions>>().Value;
            _ = services.GetRequiredService<IOptions<ResearchWorkerOptions>>().Value;
            _ = services.GetRequiredService<IOptions<CandleCacheOptions>>().Value;
        }
    }

    internal static async Task<string> ConnectionAsync(this PostgresOptions options, bool migrate, CancellationToken token)
    {
        var role = migrate ? "Migrations" : "Application";
        var credentials = migrate ? options.Migrations : options.Application;
        static string Required(string? value, string key) => !string.IsNullOrEmpty(value)
            ? value : throw new InvalidSetting("Postgres:" + key, "значение обязательно");
        var connection = new NpgsqlConnectionStringBuilder
        {
            Host = Required(options.Host, "Host"),
            Port = int.TryParse(options.Port, out var port) && port is > 0 and <= 65535
                ? port : throw new InvalidSetting("Postgres:Port", "недопустимый порт"),
            Database = Required(options.Database, "Database"),
            Username = Required(credentials.Username, role + ":Username"),
        };
        var path = Required(credentials.SecretFile, role + ":SecretFile");
        string secret;
        try
        {
            secret = (await File.ReadAllTextAsync(path, token)).TrimEnd('\r', '\n');
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new InvalidSetting("Postgres:" + role + ":SecretFile", "файл секрета недоступен");
        }
        if (string.IsNullOrEmpty(secret))
        {
            throw new InvalidSetting("Postgres:" + role, "пустой файл секрета");
        }
        connection["Password"] = secret;
        return connection.ConnectionString;
    }

    private static bool Flag(string value, string key) =>
        bool.TryParse(value, out var result) ? result : throw new InvalidSetting(key, "ожидается true или false");

    private static string RequiredPath(string? value, string key) =>
        !string.IsNullOrWhiteSpace(value) && value.IndexOfAny(Path.GetInvalidPathChars()) < 0
            ? value : throw new InvalidSetting(key, "нужен допустимый путь");

    private static TimeSpan Interval(string value, string key, int scale = 1000) =>
        int.TryParse(value, out var number) && number > 0 && number <= int.MaxValue / scale
            ? TimeSpan.FromMilliseconds(number * scale)
            : throw new InvalidSetting(key, "ожидается положительный интервал в допустимом диапазоне");

    private static Uri Address(string value, string key, int? port = null)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ||
            uri.UserInfo.Length != 0 || uri.PathAndQuery != "/" || uri.Fragment.Length != 0 ||
            (!uri.IsLoopback && uri.IdnHost != (port.HasValue ? "web" : "coordinator")) ||
            (port.HasValue && uri.Port != port))
        {
            throw new InvalidSetting(key, port.HasValue ? "нужен внутренний адрес MCP на порту 8081" : "требуется внутренний адрес coordinator или локальный адрес");
        }
        return uri;
    }
}
