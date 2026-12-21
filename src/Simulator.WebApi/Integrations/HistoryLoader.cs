using System.Text.Json;
using Npgsql;

namespace Simulator.WebApi.Integrations;

internal sealed class HistoryLoader(History history, IBybitMinutes market)
{
    // Очередь пропусков принадлежит конкретному запуску.
    internal HistoryDownload ForRun() => new(history, market, this);

    internal static bool NoSpace(Exception error) =>
        error is PostgresException { SqlState: PostgresErrorCodes.DiskFull } ||
        error.InnerException is { } inner && NoSpace(inner);

    internal Research DiskFull(Research run)
    {
        var next = run.Preparation ?? new Preparation([], (long)(run.Conditions.End - run.Conditions.Start).TotalMinutes);
        var remaining = next.Required * run.Instruments().Length - next.Counts.Values.Sum();
        var reason = Space(remaining) ??
            "PostgreSQL не может выделить место для записи. Освободите место на томе базы и повторите запуск.";
        return (run with { Preparation = next with { Space = true } }).Finish(ResearchStatus.Error, reason);
    }

    public string? Space(long remaining)
    {
        // PostgreSQL хранит временные файлы на том же томе, что и данные.
        // К API подключён только пустой каталог с этого тома.
        var path = Environment.GetEnvironmentVariable("POSTGRES_SPACE_PATH");
        if (string.IsNullOrEmpty(path))
        {
            return null;
        }

        var free = new DriveInfo(path).AvailableFreeSpace;
        return SpaceBudget.Check(remaining, free, free, true);
    }

    public async Task Save(List<Minute> bars, CancellationToken token)
    {
        foreach (var portion in bars.Chunk(250))
        {
            await history.ImportAsync(portion.Select(x => JsonSerializer.Serialize(x, ResearchStore.Json)).ToArray(), token);
        }
    }
}
