using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Caching.Memory;

namespace Simulator.WebApi.Integrations;

internal sealed class DeliveryReceipts(ResearchJournal journal) : IDisposable
{
    private readonly MemoryCache pending = new(new MemoryCacheOptions { SizeLimit = 4096 });
    private sealed class Receipt(string id, long version, bool signal)
    {
        private int consumed;

        public bool Take(string runId, long receivedVersion, bool fromHub) =>
            id == runId && version == receivedVersion && signal == fromHub &&
            Interlocked.Exchange(ref consumed, 1) == 0;
    }

    internal string Issue(Research run, bool signal)
    {
        var ticket = Guid.NewGuid().ToString("N");
        pending.Set(ticket, new Receipt(run.Id, run.Version, signal),
            new MemoryCacheEntryOptions().SetSize(1).SetAbsoluteExpiration(TimeSpan.FromMinutes(2)));
        return ticket;
    }

    internal async Task SendAsync(IClientProxy clients, Research? run, CancellationToken token)
    {
        if (run == null)
        {
            await clients.SendAsync(ResearchContract.Snapshot, run, token);
            return;
        }

        using var span = journal.Begin(Operation.SignalRSent);
        var ticket = Issue(run, true);
        await clients.SendAsync(ResearchContract.Snapshot, run with { Session = null }, ticket, token);
        journal.Write(Operation.SignalRSent, run);
    }

    internal bool Confirm(string ticket, Research run, long version, bool signal)
    {
        if (!pending.TryGetValue<Receipt>(ticket, out var expected) || expected?.Take(run.Id, version, signal) != true)
        {
            return false;
        }

        pending.Remove(ticket);
        journal.Write(signal ? Operation.SignalRReceived : Operation.HttpReceived, run, version: version);
        return true;
    }

    public void Dispose() => pending.Dispose();
}
