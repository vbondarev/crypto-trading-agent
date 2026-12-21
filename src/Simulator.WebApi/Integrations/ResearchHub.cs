using Microsoft.AspNetCore.SignalR;

namespace Simulator.WebApi.Integrations;

internal sealed class ResearchHub(IResearchStore store, DeliveryReceipts receipts) : Hub
{
    public override Task OnDisconnectedAsync(Exception? exception)
    {
        (Context.Items["revocation"] as IDisposable)?.Dispose();
        return base.OnDisconnectedAsync(exception);
    }

    public override async Task OnConnectedAsync()
    {
        var viewer = Context.GetHttpContext()!.Viewer();
        var group = viewer.Profile.ToString("N");
        Context.Items["revocation"] = viewer.Revocation.Token.Register(Context.Abort);
        await Groups.AddToGroupAsync(Context.ConnectionId, group, Context.ConnectionAborted);
        await receipts.SendAsync(Clients.Caller, await store.Latest(viewer.Owner!, Context.ConnectionAborted), Context.ConnectionAborted);
        await base.OnConnectedAsync();
    }
}
