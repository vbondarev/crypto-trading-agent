using System.Runtime.CompilerServices;

namespace Simulator.DatabaseHosting.Extensions;

internal sealed class ScopedHistoryReader(IServiceScopeFactory scopes) : IHistoryReader
{
    public async Task<long> Revision(CancellationToken token = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IHistoryReader>().Revision(token);
    }

    public async IAsyncEnumerable<Minute> Stream(string symbol, int minutes, long from, long to,
        long revision, [EnumeratorCancellation] CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope();
        var history = scope.ServiceProvider.GetRequiredService<IHistoryReader>();
        await foreach (var row in history.Stream(symbol, minutes, from, to, revision, token))
        {
            yield return row;
        }
    }
}
