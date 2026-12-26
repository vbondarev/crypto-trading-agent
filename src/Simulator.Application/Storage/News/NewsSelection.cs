using Simulator.Application.Storage.Repositories;

namespace Simulator.Application.Storage.News;

internal sealed record NewsSelection(Guid Storage, long Generation, NewsChannel[] Channels)
{
    internal sealed record Request(NewsSelection Selection, string Options, long From, long Until);
    public Dictionary<string, string> Exclusions { get; init; } = [];

    internal NewsSelection Limit(int maximum)
    {
        var skipped = new Dictionary<string, string>(Exclusions);
        foreach (var item in Channels.Skip(maximum))
        {
            skipped[item.Id] = "Лимит каналов";
        }
        return this with { Channels = [.. Channels.Take(maximum)], Exclusions = skipped };
    }

    internal string Key(string run, string digest) =>
        ResearchStore.Hash($"{Storage:N}:{Generation}:{run}:{digest}");
}
