using Simulator.Persistence.Database;

namespace Simulator.Postgres.Tests;

internal sealed class TestStores(ResearchDbFactory contexts)
{
    internal TestStores(string connection) : this(new ResearchDbFactory(connection)) { }

    internal ResearchDbFactory Contexts { get; } = contexts;
    internal ResearchStore Research { get; } = new(contexts);
    internal MarketInputStore Market { get; } = new(contexts);
    internal ResearchNewsStore News { get; } = new(contexts);
    internal PublicNewsStore Archive { get; } = new(contexts);
}
