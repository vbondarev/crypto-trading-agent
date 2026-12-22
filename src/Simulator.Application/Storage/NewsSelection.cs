namespace Simulator.Application.Storage;

internal sealed record NewsSelection(Guid Storage, long Generation, NewsChannel[] Channels)
{
    internal string Key(string run, string digest) =>
        ResearchStore.Hash($"{Storage:N}:{Generation}:{run}:{digest}");
}
