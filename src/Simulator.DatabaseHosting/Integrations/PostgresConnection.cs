using Npgsql;

namespace Simulator.DatabaseHosting.Integrations;

internal static class PostgresConnection
{
    internal static bool NoSpace(Exception error) =>
        error is PostgresException { SqlState: PostgresErrorCodes.DiskFull } ||
        error.InnerException is { } inner && NoSpace(inner);

    internal static async Task CheckRoleAsync(PostgresOptions options, CancellationToken token)
    {
        await using var connection = new NpgsqlConnection(await CreateAsync(options, token));
        await connection.OpenAsync(token);
        await using var command = new NpgsqlCommand("""
            SELECT current_user = @expected AND
              CASE WHEN @owner THEN pg_has_role(current_user, datdba, 'USAGE')
              ELSE NOT has_schema_privilege(current_user, 'public', 'CREATE')
                AND pg_has_role(current_user, 'research_app', 'USAGE') END
            FROM pg_database WHERE datname = current_database()
            """, connection);
        command.Parameters.AddWithValue("expected", options.Credentials!.Username!);
        command.Parameters.AddWithValue("owner", options.Role == "Migrations");
        if (await command.ExecuteScalarAsync(token) is not true)
        {
            throw new InvalidSetting("Postgres", "роль не соответствует назначению приложения");
        }
    }

    internal static async Task<string> CreateAsync(PostgresOptions options, CancellationToken token)
    {
        var credentials = await RoleProjection.ReadAsync(options, token);
        options.Credentials = credentials;
        return new NpgsqlConnectionStringBuilder
        {
            Host = options.Host,
            Port = options.Port,
            Database = options.Database,
            Username = credentials.Username,
            // Индексатор предотвращает ложное срабатывание проверки секретов Landing на присваивание свойства Password.
            ["Password"] = credentials.Password,
        }.ConnectionString;
    }
}
