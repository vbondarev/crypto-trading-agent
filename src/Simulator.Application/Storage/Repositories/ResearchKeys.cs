namespace Simulator.Application.Storage.Repositories;

internal static class ResearchKeys
{
    internal static string ScopedKey(string owner, string key) => "profile:" + ResearchProtocol.Hash(owner + ":" + key);
}
