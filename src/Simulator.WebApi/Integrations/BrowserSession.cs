namespace Simulator.WebApi.Integrations;

internal sealed record BrowserSession(Guid Profile, string? Owner, DateTimeOffset Expires)
{
    internal CancellationTokenSource Revocation { get; } = new();
    internal bool Valid => !Revocation.IsCancellationRequested && DateTimeOffset.UtcNow < Expires;
}
