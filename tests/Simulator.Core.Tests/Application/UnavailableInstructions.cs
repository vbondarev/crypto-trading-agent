using Simulator.Application.Storage;

namespace Simulator.Core.Tests.Application;

internal sealed class UnavailableInstructions : IInstructions
{
    public string Pin() => throw new InvalidOperationException();

    public Task<string> ReadAsync(string hash, CancellationToken token) => throw new InvalidOperationException();
}
