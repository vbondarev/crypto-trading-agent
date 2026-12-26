using System.Text.Json;

namespace Simulator.Application.Storage.CandleHistory;

internal sealed class HistoryImporter(Func<Minute[], CancellationToken, Task> saveBars)
{
    private const int BatchSize = 250;

    public async Task ImportAsync(IReadOnlyList<string> portion, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var bars = portion.Select(line => JsonSerializer.Deserialize<Minute>(line, ResearchProtocol.Json)
            ?? throw new InvalidDataException()).ToArray();
        await saveBars(bars, token);
    }

    public async Task Import(IEnumerable<string> lines, CancellationToken token = default)
    {
        foreach (var batch in lines.Chunk(BatchSize))
        {
            await ImportAsync(batch, token);
        }
    }

    public async Task ImportAsync(TextReader input, CancellationToken token)
    {
        var batch = new List<string>(BatchSize);
        while (await input.ReadLineAsync(token) is { } line)
        {
            batch.Add(line);
            if (batch.Count == BatchSize)
            {
                await ImportAsync(batch, token);
                batch.Clear();
            }
        }

        if (batch.Count != 0)
        {
            await ImportAsync(batch, token);
        }
    }
}
