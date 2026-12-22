namespace Simulator.DatabaseHosting.Configuration;

internal sealed class PostgresOptions
{
    public string Host { get; set; } = string.Empty;
    public string Database { get; set; } = string.Empty;
    internal int Port { get; set; }
    internal string Role { get; set; } = string.Empty;
    internal string Username { get; set; } = string.Empty;
    internal string SecretFile { get; set; } = string.Empty;
}
