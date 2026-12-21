using Npgsql;

namespace Simulator.WebApi.Extensions;

internal static class SettingsExtensions
{
    public static IConfiguration LoadResearchSettings(this WebApplicationBuilder builder)
    {
        // Настройки исследования не меняют адреса прослушивания и политику хоста.
        var config = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.json"), false, false);
        if (Environment.GetEnvironmentVariable("RESEARCH_SETTINGS") is { } path)
        {
            try
            {
                var root = builder.Environment.WebRootPath ?? Path.Combine(builder.Environment.ContentRootPath, "wwwroot");
                var fullPath = Path.GetFullPath(path);
                var relative = Path.GetRelativePath(root, fullPath);
                if (!Path.IsPathRooted(relative) && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                {
                    throw new InvalidSetting("RESEARCH_SETTINGS", "файл должен находиться вне публичного каталога");
                }

                using var input = File.OpenRead(fullPath);
                var external = new ConfigurationBuilder().AddJsonStream(input).Build();
                config.AddInMemoryCollection(external.AsEnumerable().Where(pair =>
                    pair.Key.Contains(':') && !pair.Key.StartsWith("Kestrel:", StringComparison.OrdinalIgnoreCase)));
            }
            catch (Exception error) when (error is not InvalidSetting)
            {
                throw new InvalidSetting("RESEARCH_SETTINGS", "файл недоступен или содержит некорректный JSON");
            }
        }

        return config.AddEnvironmentVariables().Build();
    }

    internal static async Task<string> DatabaseConnection(this IConfiguration config, bool migrate = false, CancellationToken token = default)
    {
        var role = migrate ? "Migrations" : "Application";
        string Required(string name) => config["Postgres:" + name] is { Length: > 0 } value
            ? value : throw new InvalidSetting("Postgres:" + name, "значение обязательно");
        var connection = new NpgsqlConnectionStringBuilder
        {
            Host = Required("Host"),
            Port = int.TryParse(Required("Port"), out var port) && port is > 0 and <= 65535
                ? port : throw new InvalidSetting("Postgres:Port", "недопустимый порт"),
            Database = Required("Database"),
            Username = Required(role + ":Username"),
        };
        var secret = (await File.ReadAllTextAsync(Required(role + ":SecretFile"), token)).TrimEnd('\r', '\n');
        if (string.IsNullOrEmpty(secret))
        {
            throw new InvalidSetting("Postgres:" + role, "пустой файл секрета");
        }

        connection["Password"] = secret;
        return connection.ConnectionString;
    }

    public static StorageOptions StorageSettings(this IConfiguration config, bool import) =>
        new(config.RequiredPath("Storage:Directory", "RESEARCH_HOME"),
            import ? null : config.RequiredPath("Storage:Bundle", "BUNDLE"),
            import ? null : config.RequiredPath("Storage:Archive", "ARCHIVE"));

    public static CoordinatorOptions CoordinatorSettings(this IConfiguration config) =>
        new(Address(config, "Coordinator:Address"), Interval(config, "Coordinator:TimeoutSeconds"));

    public static ResearchWorkerOptions WorkerSettings(this IConfiguration config) =>
        new(Interval(config, "ResearchWorker:PollMilliseconds", 1));

    public static CodexOptions CodexSettings(this IConfiguration config)
    {
        if (Environment.GetEnvironmentVariable("CODEX_SIMULATION") != "1" &&
            string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CODEX_HOME")))
        {
            throw new InvalidSetting("CODEX_HOME", "требуется каталог для сеанса Codex");
        }

        return new(Address(config, "Codex:McpAddress", 8081), Interval(config, "Codex:InterruptSeconds"),
            Interval(config, "Codex:CompletionSeconds"));
    }

    public static string RequiredPath(this IConfiguration config, string key, string alias)
    {
        var source = config[alias] == null ? key : alias;
        var value = config[source];
        return !string.IsNullOrWhiteSpace(value) && value.IndexOfAny(Path.GetInvalidPathChars()) < 0
            ? value : throw new InvalidSetting(source, "нужен допустимый путь");
    }

    private static TimeSpan Interval(IConfiguration config, string key, int scale = 1000) =>
        int.TryParse(config[key], out var number) && number > 0 && number <= int.MaxValue / scale
            ? TimeSpan.FromMilliseconds(number * scale)
            : throw new InvalidSetting(key, "ожидается положительный интервал в допустимом диапазоне");

    private static Uri Address(IConfiguration config, string key, int? port = null)
    {
        if (!Uri.TryCreate(config[key], UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ||
            uri.UserInfo.Length != 0 || uri.PathAndQuery != "/" || uri.Fragment.Length != 0 ||
            (!uri.IsLoopback && uri.IdnHost != (port.HasValue ? "web" : "coordinator")) ||
            (port.HasValue && uri.Port != port))
        {
            throw new InvalidSetting(key, port.HasValue ? "нужен внутренний адрес MCP на порту 8081" : "требуется внутренний адрес coordinator или локальный адрес");
        }

        return uri;
    }
}
