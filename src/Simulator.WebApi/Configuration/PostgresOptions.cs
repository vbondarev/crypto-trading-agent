namespace Simulator.WebApi.Configuration;

internal sealed class PostgresOptions
{
    public string Host { get; set; } = "";
    public string Port { get; set; } = "";
    public string Database { get; set; } = "";
    public Credentials Application { get; set; } = new();
    public Credentials Migrations { get; set; } = new();

    internal string ConnectionString { get; set; } = null!;

    internal sealed class Credentials
    {
        public string Username { get; set; } = "";
        public string SecretFile { get; set; } = "";
    }
}
