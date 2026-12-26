using Simulator.DatabaseHosting.Integrations;

namespace Simulator.WebApi.Integrations;

internal sealed class HistoryDownload(ICandleReader history, HistoryPreparation preparation, HistoryLoader loader, ResearchJournal? log)
{
    private readonly Queue<(string Symbol, long From, long To, bool Repeated)> pending = new();
    internal SharedPage Pages { get; } = loader.CreatePages();
    private string? current;
    private const long MinuteMs = 60000;

    private async Task<Preparation> Scan(Research run, CancellationToken token)
    {
        log?.Write(Operation.PrepareHistory, run);
        pending.Clear();
        Pages.Reset();
        var from = run.Conditions.Start.ToUnixTimeMilliseconds();
        var to = run.Conditions.End.ToUnixTimeMilliseconds();
        var required = (to - from) / MinuteMs;
        var counts = new Dictionary<string, long>();
        foreach (var symbol in run.Instruments())
        {
            counts[symbol] = required;
            await foreach (var gap in CandleCoverage.Gaps(history.Read(symbol, from, to, long.MaxValue, token), from, to, token))
            {
                counts[symbol] -= (gap.To - gap.From) / MinuteMs;
                pending.Enqueue((symbol, gap.From, gap.To, false));
            }
            log?.Write(Operation.CoverageChecked, run, candles: new CandleProgress(symbol, 1, from, to, counts[symbol]));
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

        var progress = current != run.Id || run.Preparation == null ? await Scan(run, token) : run.Preparation;
        if (!pending.TryPeek(out var part))
        {
            current = null;
            return await preparation.Prepare(run with { Preparation = progress with { Symbol = null }, Reason = null }, token);
        }

        var (symbol, from, end, repeated) = part;
        var to = Math.Min(end, from + 1000 * MinuteMs);
        var next = progress with { Symbol = symbol, From = from, To = end };
        if (run.Preparation == null || progress.Symbol != symbol || progress.From != from)
        {
            return run with { Preparation = next, Reason = null };
        }

        var remaining = progress.Counts.Sum(x => progress.Required - x.Value);
        var requesting = false;
        try
        {
            if (loader.Space(remaining) != null)
            {
                return loader.DiskFull(run with { Preparation = next });
            }

            var defects = new Dictionary<long, string>();
            requesting = true;
            var bars = await Pages.Read(symbol, 1, from, to,
                repeated ? to : run.Conditions.End.ToUnixTimeMilliseconds(), token, defects, run);
            requesting = false;
            pending.Dequeue();
            var counts = new Dictionary<string, long>(next.Counts);
            counts[symbol] += bars.Count;
            next = next with { Counts = counts, From = to };
            foreach (var gap in CandleCoverage.Gaps(bars, from, to))
            {
                if (repeated)
                {
                    return HistoryPreparation.Missing(run with { Preparation = next with { From = gap.From, To = gap.To } },
                        symbol, gap.From, defects.GetValueOrDefault(gap.From, "пропуск свечи") + " после повтора");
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
        catch (Exception error) when (PostgresConnection.NoSpace(error))
        {
            return loader.DiskFull(run with { Preparation = next });
        }
        catch (Exception error) when (requesting && !token.IsCancellationRequested && SharedPage.SourceFailure(error))
        {
            current = null;
            var reason = error is OperationCanceledException ? "Превышено время ожидания ответа" : "Не удалось получить данные";
            return run with { Reason = $"{reason} Bybit для {symbol}", Preparation = next with { Retry = true } };
        }
    }
}
