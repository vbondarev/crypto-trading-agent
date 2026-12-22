using Npgsql;

namespace Simulator.DatabaseHosting.Integrations;

internal static class PostgresConnection
{
    internal static async Task<string> CreateAsync(PostgresOptions options, CancellationToken token)
    {
        var key = $"Postgres:{options.Role}:SecretFile";
        string secret;
        try
        {
            secret = (await File.ReadAllTextAsync(options.SecretFile, token)).TrimEnd('\r', '\n');
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new InvalidSetting(key, "файл секрета недоступен");
        }
        if (string.IsNullOrEmpty(secret))
        {
            throw new InvalidSetting(key, "пустой файл секрета");
        }

        return new NpgsqlConnectionStringBuilder
        {
            Host = options.Host,
            Port = options.Port,
            Database = options.Database,
            Username = options.Username,
            ["Password"] = secret,
        }.ConnectionString;
    }
}
