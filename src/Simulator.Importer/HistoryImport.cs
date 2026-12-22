namespace Simulator.Importer;

internal static class HistoryImport
{
    public static async Task ImportHistoryAsync(History history, TextReader input, CancellationToken token)
    {
        var batch = new List<string>(250);
        while (await input.ReadLineAsync(token) is { } line)
        {
            batch.Add(line);
            if (batch.Count == 250)
            {
                await history.ImportAsync(batch, token);
                batch.Clear();
            }
        }

        if (batch.Count != 0)
        {
            await history.ImportAsync(batch, token);
        }
    }
}
