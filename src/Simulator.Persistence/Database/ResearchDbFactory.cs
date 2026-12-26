namespace Simulator.Persistence.Database;

internal sealed class ResearchDbFactory(string connection)
{
    internal ResearchDb Open() => new(connection);
}
