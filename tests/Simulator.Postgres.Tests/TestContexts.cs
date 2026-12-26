using Simulator.Persistence.Database;

namespace Simulator.Postgres.Tests;

internal sealed class TestContexts(string connection)
{
    internal ResearchDb Open() => new(connection);
}
