using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using Serilog.Events;
using Simulator.Contracts.Diagnostics;

namespace Simulator.Application.Storage.CandleHistory;

using Research = Simulator.Contracts.Studies.Research;

// Один проход по странице. Повтор дефектов решает вызывающий сценарий.
internal sealed class SharedPage(ICandleReader history, IPageReservations reservations, Func<string, long, long, CancellationToken,
    Dictionary<long, string>?, int, Task<List<Minute>>> download, Func<long, bool>? space = null,
    ResearchJournal? log = null)
{
    internal static bool SourceFailure(Exception error) =>
        error is HttpRequestException or OperationCanceledException or JsonException or InvalidDataException
            or KeyNotFoundException or FormatException or OverflowException or InvalidOperationException;

    // Состояние пропусков и ошибок следующих страниц принадлежит одному проходу исследования.
    private readonly HashSet<(string Symbol, int Minutes, long At)> missing = [];

    private readonly Dictionary<(string Symbol, int Minutes), (long From, long To, ExceptionDispatchInfo Error)> failures = [];

    internal void Reset()
    {
        missing.Clear();
        failures.Clear();
    }

    private HashSet<long> Attempted(string symbol, int minutes, long from, long to, bool consume)
    {
        var result = new HashSet<long>();
        if (missing.Count != 0)
        {
            for (var at = from; at < to; at += minutes * 60000L)
            {
                var key = (symbol, minutes, at);
                if (consume ? missing.Remove(key) : missing.Contains(key))
                {
                    result.Add(at);
                }
            }
        }
        return result;
    }

    internal async Task<List<Minute>> Read(string symbol, int minutes, long from, long to, long limit,
        CancellationToken token, Dictionary<long, string>? defects = null, Research? run = null)
    {
        if (minutes is not (1 or 60) || to <= from || to - from > minutes * 60000000L || limit < to)
        {
            throw new InvalidDataException();
        }
        var key = (symbol, minutes);
        if (failures.TryGetValue(key, out var failure) && failure.From < to && failure.To > from)
        {
            failures.Remove(key);
            // Пока ждали пересечение, другой участник мог уже закрыть этот пропуск.
            var covered = await history.Read(symbol, failure.From, failure.To, long.MaxValue, token,
                minutes: minutes).CountAsync(token);
            if (!CandleCoverage.Complete(covered, failure.From, failure.To, minutes))
            {
                failure.Error.Throw();
            }
        }
        if (history.Cached)
        {
            var cached = await history.Read(symbol, from, to, long.MaxValue, token, minutes: minutes).ToListAsync(token);
            if (CandleCoverage.Complete(cached.Count, from, to, minutes))
            {
                return cached;
            }
        }
        var attempted = Attempted(symbol, minutes, from, to, true);
        var measurement = log?.Measure();
        var waiting = false;
        var page = new CandleProgress(symbol, minutes, from, to);
        var idle = Stopwatch.StartNew();
        var ahead = to;
        var count = -1;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var (lease, bars, busy) = await reservations.Reserve(symbol, minutes, from, to, attempted, token);
            if (bars.Count > count)
            {
                count = bars.Count;
                idle.Restart();
            }
            if (lease == null && !busy)
            {
                measurement?.Finish(Operation.PageAvailable, run, LogEventLevel.Debug,
                    candles: page with { Covered = bars.Count });
                return bars;
            }
            if (busy && !waiting)
            {
                waiting = true;
                log?.Write(Operation.PageWaiting, run, LogEventLevel.Debug, candles: page with { Covered = bars.Count });
            }
            if (idle.Elapsed >= TimeSpan.FromSeconds(120))
            {
                var timeout = new TaskCanceledException("Истекло ожидание свечей");
                if (lease != null)
                {
                    await Release(lease.Id, timeout, run);
                }
                token.ThrowIfCancellationRequested();
                measurement?.Finish(Operation.PageTimeout, run, LogEventLevel.Warning, idle: idle,
                    candles: page with { Covered = bars.Count });
                throw timeout;
            }

            // При занятом начале не ждём за ним свободные страницы того же диапазона.
            var prefetch = lease == null;
            if (prefetch && ahead < limit && !failures.ContainsKey(key))
            {
                var end = Math.Min(limit, ahead + minutes * 60000000L);
                if (space?.Invoke((end - ahead) / (minutes * 60000L)) == false)
                {
                    ahead = limit;
                    continue;
                }
                var skipped = Attempted(symbol, minutes, ahead, end, false);
                lease = (await reservations.Reserve(symbol, minutes, ahead, end, skipped, token)).Lease;
                ahead = lease?.EndAt ?? end;
                if (lease == null)
                {
                    continue;
                }
            }
            if (lease == null)
            {
                await Task.Delay(100, token);
                continue;
            }

            // Отмена участника прерывает только его ожидание уже начатого запроса.
            var work = Fetch(symbol, lease, prefetch ? null : defects, run);
            try
            {
                if (await work.WaitAsync(token) is { } saved)
                {
                    idle.Restart();
                    for (var at = lease.StartAt; at < lease.EndAt; at += minutes * 60000L)
                    {
                        if (!prefetch)
                        {
                            attempted.Add(at);
                        }
                        else if (!saved.Contains(at))
                        {
                            missing.Add((symbol, minutes, at));
                        }
                    }
                }
            }
            catch (Exception error) when (prefetch && !token.IsCancellationRequested && SourceFailure(error))
            {
                // Штатный обработчик повтора должен получить ошибку именно своей страницы.
                failures[key] = (lease.StartAt, lease.EndAt, ExceptionDispatchInfo.Capture(error));
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                _ = work.ContinueWith(t => { _ = t.Exception; }, CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
                throw;
            }
        }
    }

    private async Task<HashSet<long>?> Fetch(string symbol, PageReservation lease, Dictionary<long, string>? defects, Research? run)
    {
        var page = new CandleProgress(symbol, lease.Minutes, lease.StartAt, lease.EndAt);
        using var measurement = log?.Start(Operation.PageRequested, run, LogEventLevel.Debug, candles: page);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        try
        {
            var rows = await download(symbol, lease.StartAt, lease.EndAt, timeout.Token, defects, lease.Minutes)
                .WaitAsync(timeout.Token);
            var saved = await reservations.Publish(symbol, lease, rows, timeout.Token);
            if (saved != null && history.Cached)
            {
                await history.Read(symbol, lease.StartAt, lease.EndAt, long.MaxValue, timeout.Token,
                    minutes: lease.Minutes).CountAsync(timeout.Token);
            }
            var operation = saved == null ? Operation.ReservationExpired :
                saved.Count == page.Expected ? Operation.PageCommitted : Operation.PageIncomplete;
            measurement?.Finish(operation, run, operation == Operation.PageCommitted ? LogEventLevel.Debug : LogEventLevel.Warning,
                candles: page with { Covered = saved?.Count });
            return saved;
        }
        catch (Exception failure)
        {
            await Release(lease.Id, failure, run);
            measurement?.Finish(Operation.PageFailed, run, SourceFailure(failure) ? LogEventLevel.Warning : LogEventLevel.Error,
                error: failure, candles: page);
            throw;
        }
    }

    private async Task Release(Guid id, Exception failure, Research? run)
    {
        using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            await reservations.Release(id, cleanup.Token);
        }
        catch (Exception error)
        {
            // Срок БД ограничит оставшийся резерв. Сохраняем первопричину и тип сбоя очистки.
            failure.Data["LeaseCleanup"] = error.GetType().Name;
            log?.Write(Operation.ReservationCleanupFailed, run, LogEventLevel.Warning, error: error);
        }
    }
}
