using Npgsql;

namespace Simulator.WebApi.Integrations;

internal sealed class HistoryLoader(History history, IBybitMinutes market, string? postgresSpacePath, ResearchJournal? log = null)
{
    // Очередь пропусков принадлежит конкретному запуску.
    internal HistoryDownload ForRun() => new(history, this, log);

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
        if (string.IsNullOrEmpty(postgresSpacePath))
        {
            return null;
        }

        var free = new DriveInfo(postgresSpacePath).AvailableFreeSpace;
        return SpaceBudget.Check(remaining, free, free, true);
    }

    internal Task<List<Minute>> Stored(string symbol, int minutes, long from, long to, CancellationToken token) =>
        history.Read(symbol, from, to, long.MaxValue, token, minutes: minutes).ToListAsync(token).AsTask();

    internal SharedPage CreatePages() => new(history, market.Page, count => Space(count) == null, log);
}
