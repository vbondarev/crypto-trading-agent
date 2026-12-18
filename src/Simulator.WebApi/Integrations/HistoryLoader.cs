using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Simulator.WebApi.Integrations;

internal sealed class HistoryLoader(History history, BybitMinutes market, StorageOptions options)
{
    private readonly Queue<(string Symbol, long From, long To, bool Repeated)> pending = new();
    private string? current;
    private const long MinuteMs = 60000;

    public string? Space(long remaining)
    {
        var folder = options.Directory;
        var temp = Environment.GetEnvironmentVariable("SQLITE_TMPDIR") ?? Path.GetTempPath();
        var drives = DriveInfo.GetDrives().OrderByDescending(d => d.Name.Length).ToArray();
        static string Normal(string path) => Path.GetFullPath(path).Replace('\\', '/').TrimEnd('/') + "/";
        DriveInfo Volume(string path) => drives.First(d => Normal(path).StartsWith(Normal(d.Name),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));
        var db = Volume(folder);
        var tmp = Volume(temp);
        return SpaceBudget.Check(remaining, db.AvailableFreeSpace, tmp.AvailableFreeSpace, db.Name == tmp.Name);
    }

    private Preparation Scan(Research run, CancellationToken token)
    {
        pending.Clear();
        var from = run.Conditions.Start.ToUnixTimeMilliseconds();
        var to = run.Conditions.End.ToUnixTimeMilliseconds();
        var required = (to - from) / MinuteMs;
        var counts = new Dictionary<string, long>();
        foreach (var symbol in run.Instruments())
        {
            counts[symbol] = required;
            foreach (var gap in History.Gaps(history.Read(symbol, from, to, long.MaxValue, token), from, to))
            {
                counts[symbol] -= (gap.To - gap.From) / MinuteMs;
                pending.Enqueue((symbol, gap.From, gap.To, false));
            }
        }

        current = run.Id;
        return new(counts, required, Resumed: run.Preparation != null || counts.Values.Any(n => n > 1));
    }

    public async Task<Research> Step(Research run, CancellationToken token)
    {
        if (run.Preparation?.Retry == true)
        {
            return run;
        }

        var progress = current != run.Id || run.Preparation == null ? Scan(run, token) : run.Preparation;
        if (!pending.TryPeek(out var part))
        {
            current = null;
            return history.Prepare(run with { Preparation = progress with { Symbol = null }, Reason = null }, token);
        }

        var (symbol, from, end, repeated) = part;
        var to = Math.Min(end, from + 1000 * MinuteMs);
        var next = progress with { Symbol = symbol, From = from, To = end };
        if (run.Preparation == null || progress.Symbol != symbol || progress.From != from)
        {
            return run with { Preparation = next, Reason = null };
        }

        var remaining = progress.Counts.Sum(x => progress.Required - x.Value);
        Research Full(string reason) => (run with { Preparation = next with { Space = true } }).Finish(ResearchStatus.Error, reason);
        try
        {
            if (Space(remaining) is { } problem)
            {
                return Full(problem);
            }

            var bars = await market.Page(symbol, from, to, token);
            await Save(bars, token);
            pending.Dequeue();
            var counts = new Dictionary<string, long>(next.Counts);
            counts[symbol] += bars.Count;
            next = next with { Counts = counts, From = to };
            foreach (var gap in History.Gaps(bars, from, to))
            {
                if (repeated)
                {
                    return History.Missing(run with { Preparation = next with { From = gap.From, To = gap.To } },
                        symbol, gap.From, "пропуск или некорректная свеча после повтора");
                }

                pending.Enqueue((symbol, gap.From, gap.To, true));
            }

            if (to < end)
            {
                pending.Enqueue((symbol, to, end, repeated));
            }

            if (pending.TryPeek(out var upcoming))
            {
                next = next with { Symbol = upcoming.Symbol, From = upcoming.From, To = upcoming.To };
            }

            return run with { Preparation = next };
        }
        catch (SqliteException error) when (error.SqliteErrorCode == 13)
        {
            return Full(Space(remaining) ?? "База заполнена. Освободите дополнительно не менее 8 МиБ для записи.");
        }
        catch (Exception error) when (!token.IsCancellationRequested && error is HttpRequestException or TaskCanceledException
            or JsonException or KeyNotFoundException or InvalidOperationException or InvalidDataException)
        {
            current = null;
            var reason = error is TaskCanceledException ? "Превышено время ожидания ответа" : "Не удалось получить данные";
            return run with { Reason = $"{reason} Bybit для {symbol}", Preparation = next with { Retry = true } };
        }
    }

    public async Task Save(List<Minute> bars, CancellationToken token)
    {
        foreach (var portion in bars.Chunk(250))
        {
            await history.ImportAsync(portion.Select(x => JsonSerializer.Serialize(x, ResearchStore.Json)).ToArray(), token);
        }
    }
}
