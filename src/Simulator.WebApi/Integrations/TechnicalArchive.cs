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
            await store.Read(id, token) is not { Conclusion: not null, TechnicalDigest: { } digest } run ||
            (run.SearchState == null && (run.Active || run.State != ResearchStatus.MarketReady)))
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
        var run = await store.Read(id, token);
        if (run?.ApiVersion != ResearchContract.ApiVersion)
        {
            return Results.Content(json, "application/json");
        }
        var extra = Statistics(run);
        if (extra == null)
        {
            return Results.NotFound();
        }
        var document = System.Text.Json.Nodes.JsonNode.Parse(json)!.AsObject();
        document["statistics"] = System.Text.Json.JsonSerializer.SerializeToNode(extra, ResearchProtocol.Json);
        return Results.Json(document);
    }

    internal static object? Statistics(Research run)
    {
        if (run.Statistics is not { State: "accepted", Verdict: { } verdict } || MarketMcp.Stored(run) is not { } report)
        {
            return null;
        }
        var tests = HypothesisCatalog.Enumerate(run.Conditions.Symbol, report.Settings).ToArray();
        // Локальные справочники вместо повторения названий в каждом пустом срезе.
        var slices = tests.Select(x => x.Slice).Distinct().Select((s, i) => (s, i)).ToDictionary(x => x.s, x => x.i);
        var rules = tests.Select(x => (x.Family, x.Variant)).Distinct().Select((r, i) => (r, i)).ToDictionary(x => x.r, x => x.i);
        return new
        {
            report, run.Conditions.Side, explorations = run.Explorations ?? [], verdict = System.Text.Json.Nodes.JsonNode.Parse(verdict),
            slices = slices.Keys, rules = rules.Keys.Select(r => new[] { r.Family, r.Variant }),
            index = tests.Select(t => new[] { slices[t.Slice], rules[(t.Family, t.Variant)] }),
        };
    }

    internal sealed record Grant(string Ticket);

    public void Dispose() => tickets.Dispose();
}
