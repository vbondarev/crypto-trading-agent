using Microsoft.Extensions.Caching.Memory;

namespace Simulator.WebApi.Integrations;

internal sealed class TechnicalArchive : IDisposable
{
    private readonly MemoryCache tickets = new(new MemoryCacheOptions { SizeLimit = 1024 });

    private sealed class Permit(string owner, string id, string digest)
    {
        private int consumed;

        internal (string Owner, string Digest)? Take(string run) =>
            run == id && Interlocked.Exchange(ref consumed, 1) == 0 ? (owner, digest) : null;
    }

    internal static async Task<string?> Ready(string id, string owner, IResearchReports store, CancellationToken token)
    {
        if ((await store.Access(id, token))?.Owner != owner ||
            await store.Read(id, token) is not { Active: false, State: ResearchStatus.MarketReady,
                Conclusion: not null, TechnicalDigest: { } digest })
        {
            return null;
        }
        return digest;
    }

    internal string Issue(string owner, string id, string digest)
    {
        var key = Guid.NewGuid().ToString("N");
        tickets.Set(key, new Permit(owner, id, digest),
            new MemoryCacheEntryOptions().SetSize(1).SetAbsoluteExpiration(TimeSpan.FromMinutes(1)));
        return key;
    }

    internal static async Task<IResult> Read(string id, Grant grant, TechnicalArchive archive,
        IResearchReports store, CancellationToken token)
    {
        if (string.IsNullOrEmpty(grant.Ticket) ||
            !archive.tickets.TryGetValue<Permit>(grant.Ticket, out var permit) ||
            permit?.Take(id) is not { } access ||
            await Ready(id, access.Owner, store, token) != access.Digest ||
            await store.Technical(id, access.Digest, token) is not { } json)
        {
            return Results.NotFound();
        }
        return Results.Content(json, "application/json");
    }

    internal sealed record Grant(string Ticket);

    public void Dispose() => tickets.Dispose();
}
