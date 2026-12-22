namespace Simulator.DatabaseHosting.Configuration;

internal sealed class PostgresOptions
{
    public string Host { get; set; } = string.Empty;
    public string Database { get; set; } = string.Empty;
    internal int Port { get; set; }
    internal string Role { get; set; } = string.Empty;
    internal bool Web { get; set; }
    internal RoleProjection? Credentials { get; set; }
    internal Func<Stream>? OpenProjection { get; set; }
}
