using static Simulator.Hosting.Extensions.SettingsExtensions;

namespace Simulator.DatabaseHosting.Extensions;

internal static class DatabaseSettings
{
    internal static void AddPostgresOptions(this IServiceCollection services, IConfiguration settings, string role)
    {
        var credentials = settings.GetSection("Postgres:" + role);
        services.StartupOptions<PostgresOptions>().Bind(settings.GetSection("Postgres"))
            .Configure(o =>
            {
                o.Port = Number(settings["Postgres:Port"]);
                o.Role = role;
                o.Username = credentials["Username"] ?? string.Empty;
                o.SecretFile = credentials["SecretFile"] ?? string.Empty;
            })
            .Validate(o => !string.IsNullOrEmpty(o.Host), "Postgres:Host — значение обязательно.")
            .Validate(o => !string.IsNullOrEmpty(o.Database), "Postgres:Database — значение обязательно.")
            .Validate(o => o.Port is > 0 and <= 65535, "Postgres:Port — недопустимый порт.")
            .Validate(o => o.Username.Length > 0, $"Postgres:{role}:Username — значение обязательно.")
            .Validate(o => o.SecretFile.Length > 0, $"Postgres:{role}:SecretFile — значение обязательно.");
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
