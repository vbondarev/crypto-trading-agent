namespace Simulator.WebApi.Background;

internal sealed class CandleWarmup(IBybitMinutes market, HistoryLoader loader, CandleCache cache,
    ResearchJournal log, IOptions<CandleCacheOptions> options, TimeProvider? clock = null) : BackgroundService
{
    private readonly string[] symbols = options.Value.WarmupSymbols;

    private sealed class Series(string symbol, int minutes, long start, long end)
    {
        internal readonly string Symbol = symbol;
        internal readonly int Minutes = minutes;
        internal readonly long Start = start;
        internal long End = end;
        internal long Cursor = end;
        internal long Covered;
        internal Exception? Failure;
        internal long Step => Minutes * 60000L;
    }

    private long Closed(long step) => (clock ?? TimeProvider.System).GetUtcNow().ToUnixTimeMilliseconds() / step * step;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken) => await Warm(stoppingToken);

    internal async Task Warm(CancellationToken token)
    {
        using var operation = log.Start(Operation.CacheStarted, root: true);
        cache.Warming = true;
        var incomplete = false;
        try
        {
            var series = new List<Series>();
            foreach (var symbol in symbols)
            {
                foreach (var minutes in new[] { 1, 60 })
                {
                    try
                    {
                        var listing = await market.Listing(symbol, token);
                        var step = minutes * 60000L;
                        var start = (listing + step - 1) / step * step;
                        if (start <= Closed(step))
                        {
                            series.Add(new(symbol, minutes, start, Closed(step)));
                        }
                        else
                        {
                            incomplete = true;
                            Report(new(symbol, minutes, 0, 0), new InvalidDataException());
                        }
                    }
                    catch (Exception error) when (!token.IsCancellationRequested && SharedPage.SourceFailure(error))
                    {
                        incomplete = true;
                        Report(new(symbol, minutes, 0, 0), error);
                    }
                }
            }

            // Один блок каждой серии за круг. Длинная минутная история не задерживает старт остальных.
            while (series.Any(x => x.Cursor > x.Start))
            {
                foreach (var item in series.Where(x => x.Cursor > x.Start))
                {
                    var width = BlockKey.Width(item.Minutes);
                    var from = Math.Max(item.Start, (item.Cursor - 1) / width * width);
                    await Range(item, from, item.Cursor, token);
                    item.Cursor = from;
                }
            }
            foreach (var item in series)
            {
                var end = Closed(item.Step);
                await Range(item, item.End, end, token);
                item.End = Math.Max(item.End, end);
                incomplete |= item.Covered != (item.End - item.Start) / item.Step;
                Report(item, item.Failure);
            }
            operation.Finish(incomplete ? Operation.CacheIncomplete : Operation.CacheFinished,
                level: incomplete ? LogEventLevel.Warning : LogEventLevel.Information);
        }
        catch (OperationCanceledException error) when (token.IsCancellationRequested)
        {
            operation.Finish(Operation.CacheCancelled, error: error);
            throw;
        }
        catch (Exception error)
        {
            operation.Finish(Operation.CacheFailure, level: LogEventLevel.Error, error: error);
        }
        finally
        {
            cache.Warming = false;
        }
    }

    private async Task Range(Series item, long from, long end, CancellationToken token)
    {
        for (var at = from; at < end; at += 1000 * item.Step)
        {
            token.ThrowIfCancellationRequested();
            var to = Math.Min(end, at + 1000 * item.Step);
            if (loader.Space((to - at) / item.Step) != null)
            {
                throw new IOException();
            }
            List<Minute>? saved = null;
            for (var attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    var rows = await loader.CreatePages().Read(item.Symbol, item.Minutes, at, to, to, token);
                    if (rows.Count == (to - at) / item.Step || attempt == 2)
                    {
                        saved = rows;
                        break;
                    }
                }
                catch (Exception error) when (!token.IsCancellationRequested && SharedPage.SourceFailure(error))
                {
                    if (attempt == 2)
                    {
                        item.Failure ??= error;
                    }
                }
            }
            // Ошибка получения пропуска не отменяет сохранённые границы страницы.
            saved ??= await loader.Stored(item.Symbol, item.Minutes, at, to, token);
            item.Covered += saved.Count;
            foreach (var gap in History.Gaps(saved, at, to))
            {
                log.Write(Operation.CacheGap, level: LogEventLevel.Warning,
                    candles: new CandleProgress(item.Symbol, item.Minutes, gap.From, gap.To, 0), cutoff: gap.To);
            }
            await Task.Yield();
        }
    }

    private void Report(Series item, Exception? error = null)
    {
        var page = new CandleProgress(item.Symbol, item.Minutes, item.Start, item.End, item.Covered);
        var ok = error == null && page.Expected == page.Covered;
        var resident = cache.Keys.LongCount(x => x.Symbol == item.Symbol && x.Minutes == item.Minutes && x.Revision > 0);
        log.Write(ok ? Operation.CacheSeries : Operation.CacheSeriesIncomplete, level: ok ? LogEventLevel.Information : LogEventLevel.Warning,
            candles: page, error: error, resident: resident, cutoff: item.End);
    }
}
