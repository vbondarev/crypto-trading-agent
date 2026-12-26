namespace Simulator.Application.Storage.News;

internal sealed record NewsSelection(Guid Storage, long Generation, NewsChannel[] Channels)
{
    internal sealed record Request(NewsSelection Selection, string Options, long From, long Until);
    public Dictionary<string, string> Exclusions { get; init; } = [];

    internal static NewsSelection Create(Guid storage, long generation, IEnumerable<NewsDirectoryEntry> entries,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var accepted = new List<NewsChannel>();
        var ids = new HashSet<string>();
        var excluded = new Dictionary<string, string>();
        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            if (ids.Contains(entry.Id))
            {
                continue;
            }

            var channel = entry.EligibleChannel();
            if (channel != null && channel.Permitted())
            {
                ids.Add(entry.Id);
                accepted.Add(channel);
                excluded.Remove(entry.Id);
            }
            else if (channel != null && Uri.TryCreate(channel.Url, UriKind.Absolute, out var address)
                && NewsChannel.Restricted(address.IdnHost))
            {
                excluded[entry.Id] = "Ограничения издателя";
            }
            else
            {
                excluded.TryAdd(entry.Id, entry.ExclusionReason());
            }
        }

        return new(storage, generation, [.. accepted]) { Exclusions = excluded };
    }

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
        ResearchProtocol.Hash($"{Storage:N}:{Generation}:{run}:{digest}");
}
