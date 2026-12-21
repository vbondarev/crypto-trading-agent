using System.Collections.Concurrent;

namespace Simulator.WebApi.Integrations;

internal sealed class CodexService(ProfileDirectory profiles, ResearchJournal log, IHttpClientFactory clients, IOptions<CodexOptions> settings) : ISessions, IAsyncDisposable
{
    private readonly ConcurrentDictionary<string, CodexRun> turns = new(StringComparer.Ordinal);

    public Task InitializeAsync() => Task.CompletedTask;

    public Task<IResult> Handle(string id, int generation, string session, Launch? start, bool stop, bool confirmed = false, CancellationToken token = default)
    {
        if (!turns.TryGetValue(id, out var turn))
        {
            if (!stop && start == null)
            {
                return Task.FromResult<IResult>(Results.NotFound());
            }
            turn = turns.GetOrAdd(id, _ => new CodexRun(profiles, log, clients, settings.Value));
        }

        return turn.Handle(id, generation, session, start, stop, confirmed, token);
    }

    public async ValueTask DisposeAsync() =>
        await Task.WhenAll(turns.Values.Select(turn => turn.DisposeAsync().AsTask()));
}
