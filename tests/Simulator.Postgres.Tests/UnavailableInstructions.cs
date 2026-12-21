using Simulator.Application.Storage;

namespace Simulator.Postgres.Tests;

internal sealed class UnavailableInstructions : IInstructions
{
    public Task<string> Pin(CancellationToken token = default) => throw new InvalidOperationException();

    public Task<string> ReadAsync(string hash, CancellationToken token) => throw new InvalidOperationException();
}
