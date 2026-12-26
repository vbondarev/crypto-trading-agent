using Microsoft.Extensions.Logging;

namespace Simulator.Migrator;

internal static class Program
{
    public static Task Main(string[] args) => Startup.RunAsync(async () =>
    {
        var check = args is ["--check-role"];
        var initialize = args is ["init", ..];
        if (!check && !initialize && args.Length != 0)
        {
            throw new InvalidSetting("Команда", "неверный режим запуска");
        }
        var builder = Host.CreateEmptyApplicationBuilder(null);
        builder.ConfigureResearch(MigrationSettings.AddMigrationSettings);
        if (initialize)
        {
            builder.Logging.AddJsonConsole();
        }
        using var host = builder.Build();
        var token = host.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping;
        await host.Services.GetRequiredService<IAsyncStartupValidator>().ValidateAsync(token);
        var options = host.Services.GetRequiredService<PostgresOptions>();
        if (check)
        {
            await PostgresConnection.CheckRoleAsync(options, token);
            return;
        }
        var connection = await PostgresConnection.CreateAsync(options, token);
        if (initialize)
        {
            await using var db = new ResearchDb(connection);
            await InitializeAsync(db, args[1..], host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Init"), token);
            return;
        }
        await DatabaseAccess.MigrateAsync(connection, token);
    }, HistoryServices.DatabaseStartupDiagnostic);

    internal static Task<IReadOnlyDictionary<string, SeedCounts>> InitializeAsync(
        ResearchDb db, string[] arguments, ILogger logger, CancellationToken token)
    {
        var files = arguments switch
        {
            [] => DirectoryInitializer.DefaultFiles(),
            ["--directory", var path] => DirectoryInitializer.DefaultFiles(path),
            _ => Pairs(arguments),
        };
        return DirectoryInitializer.InitializeAsync(db, files, logger, token);
    }

    private static Dictionary<string, string> Pairs(string[] arguments)
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < arguments.Length; i += 2)
        {
            if (i + 1 == arguments.Length || !files.TryAdd(arguments[i], arguments[i + 1]))
            {
                throw new InvalidSetting("init", "нужны пары таблица и файл без повтора таблиц");
            }
        }
        return files;
    }
}
