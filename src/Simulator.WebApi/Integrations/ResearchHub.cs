using Microsoft.AspNetCore.SignalR;

namespace Simulator.WebApi.Integrations;

internal sealed class ResearchHub(ResearchStore store) : Hub
{
    public override async Task OnConnectedAsync()
    {
        await Clients.Caller.SendAsync(ResearchContract.Snapshot, store.Read(), Context.ConnectionAborted);
        await base.OnConnectedAsync();
    }
}
