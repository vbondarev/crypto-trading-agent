using static Simulator.Hosting.Extensions.SettingsExtensions;

namespace Simulator.DatabaseHosting.Extensions;

internal static class DatabaseSettings
{
    internal static void AddPostgresOptions(this IServiceCollection services, IConfiguration settings, string role, bool web = false)
    {
        var name = web ? "web" : role == "Migrations" ? "owner" : "app";
        services.StartupOptions<PostgresOptions>().Bind(settings.GetSection("Postgres"))
            .Configure(o =>
            {
                o.Port = Number(settings["Postgres:Port"]);
                o.Role = role;
                o.Web = web;
                o.OpenProjection = OperatingSystem.IsWindows() ? null : () => new FileStream("/run/secrets/" + name, FileMode.Open, FileAccess.Read,
                    FileShare.Read, 4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
            })
            .Validate(o => !string.IsNullOrEmpty(o.Host), "Postgres:Host — значение обязательно.")
            .Validate(o => !string.IsNullOrEmpty(o.Database), "Postgres:Database — значение обязательно.")
            .Validate(o => o.Port is > 0 and <= 65535, "Postgres:Port — недопустимый порт.")
            .Validate(_ => !settings.GetSection("Postgres:Application").Exists(), "Postgres:Application:Username, Postgres:Application:SecretFile — запрещено.")
            .Validate(_ => !settings.GetSection("Postgres:Migrations").Exists(), "Postgres:Migrations:SecretFile — запрещено.");
    }

    internal static void AddStorageOptions(this IServiceCollection services, IConfiguration settings, IConfiguration environment, bool web)
    {
        services.StartupOptions<StorageOptions>().Bind(settings.GetSection("Storage"))
            .Configure(o =>
            {
                o.Directory = environment["RESEARCH_HOME"] ?? o.Directory;
                o.Bundle = web ? environment["BUNDLE"] ?? o.Bundle : null;
                o.Archive = web ? environment["ARCHIVE"] ?? o.Archive : null;
                o.PostgresSpacePath = environment["POSTGRES_SPACE_PATH"];
                o.Simulated = environment["CODEX_SIMULATION"] == "1";
            })
            .Validate(o => ValidPath(o.Directory), PathError("RESEARCH_HOME", "Directory"))
            .Validate(o => !web || ValidPath(o.Bundle), PathError("BUNDLE", "Bundle"))
            .Validate(o => !web || ValidPath(o.Archive), PathError("ARCHIVE", "Archive"));

        string PathError(string alias, string name) =>
            (environment[alias] == null ? "Storage:" + name : alias) + " — нужен допустимый путь.";
    }
}
