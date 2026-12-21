namespace Simulator.WebApi.Integrations;

// Используется только на изолированном стенде с CODEX_SIMULATION=1.
// Сценарии подменяют исключительно ответы источника. Очередь, запись
// свечей, контроль покрытия и повтор выполняет штатный обработчик.
internal sealed class SimulatedMinutes : IBybitMinutes
{
    public Task<long> Listing(string symbol, CancellationToken token) =>
        Task.FromResult(DateTimeOffset.MaxValue.ToUnixTimeMilliseconds());

    public async Task<List<Minute>> Page(string symbol, long from, long to, CancellationToken token,
        Dictionary<long, string>? defects = null, int minutes = 1)
    {
        if (minutes != 1 || symbol is not ("SLOWUSDT" or "RETRYUSDT"))
        {
            return [];
        }

        if (symbol == "RETRYUSDT" && File.Exists("/tmp/retry-history"))
        {
            throw new HttpRequestException();
        }

        if (symbol == "SLOWUSDT" && File.Exists("/tmp/slow-history"))
        {
            await File.AppendAllTextAsync("/tmp/slow-history-entered", $"{from},{to}\n", token);
            while (File.Exists("/tmp/slow-history"))
            {
                await Task.Delay(100, token);
            }
        }

        var bars = new List<Minute>();
        for (var at = from; at < to; at += 60000)
        {
            token.ThrowIfCancellationRequested();
            bars.Add(new Minute(symbol, at, at + 60000, at + 60000, 10, 11, 9, 10, 1, ResearchContract.Source));
        }
        return bars;
    }
}
