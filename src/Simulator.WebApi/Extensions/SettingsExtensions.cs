namespace Simulator.WebApi.Extensions;

internal static class SettingsExtensions
{
    public static void LoadResearchSettings(this WebApplicationBuilder builder)
    {
        var config = builder.Configuration;
        // При запуске из другого каталога используем файл из поставки.
        config.AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.json"), false, false);
        if (Environment.GetEnvironmentVariable("RESEARCH_SETTINGS") is { } path)
        {
            try
            {
                config.AddJsonFile(Path.GetFullPath(path), false, false);
            }
            catch (Exception)
            {
                throw new InvalidSetting("RESEARCH_SETTINGS", "файл недоступен или содержит некорректный JSON");
            }
        }

        config.AddEnvironmentVariables();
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
            (port.HasValue && uri.Port != port))
        {
            throw new InvalidSetting(key, port.HasValue ? "нужен внутренний адрес MCP на порту 8081" : "нужен базовый HTTP-адрес");
        }

        return uri;
    }
}
