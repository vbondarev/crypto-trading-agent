using Microsoft.AspNetCore.SignalR;

namespace Simulator.WebApi.Integrations;

internal sealed class ResearchHub(IResearchStore store, DeliveryReceipts receipts) : Hub
{
    public override async Task OnConnectedAsync()
    {
        await receipts.SendAsync(Clients.Caller, store.Read(), Context.ConnectionAborted);
        await base.OnConnectedAsync();
    }
}
