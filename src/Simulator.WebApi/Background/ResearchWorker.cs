using Simulator.DatabaseHosting.Integrations;

namespace Simulator.WebApi.Background;

internal sealed class ResearchWorker(ScopedOperation<IResearchJournal> operations, HistoryLoader history, MarketSource market,
    CoordinatorClient coordinator, ResearchJournal log, ResearchWorkerOptions options, StructureOptions structure, SearchFlow search) : BackgroundService
{
    private sealed class Job(HistoryDownload loader) : IDisposable
    {
        internal HistoryDownload Loader = loader;
        internal Task Work = Task.CompletedTask;
        internal CancellationTokenSource? Download;
        public void Dispose() => Download?.Dispose();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var jobs = new Dictionary<string, Job>();
        var restoring = true;
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                using var span = log.Begin(Operation.Poll);
                try
                {
                    // Пока ActiveRuns читает записи, выполняющийся шаг может сохранить
                    // новую версию. Следующий шаг запустим только после свежего опроса.
                    var busy = jobs.Where(pair => !pair.Value.Work.IsCompleted).Select(pair => pair.Key).ToHashSet();
                    var active = await operations.Run(store => store.ActiveRuns(stoppingToken));
                    var ids = active.Select(r => r.Id).ToHashSet();
                    foreach (var (id, old) in jobs.ToArray())
                    {
                        if (!ids.Contains(id) && old.Work.IsCompleted)
                        {
                            old.Dispose();
                            jobs.Remove(id);
                        }
                    }

                    foreach (var run in active)
                    {
                        if (!jobs.TryGetValue(run.Id, out var job))
                        {
                            job = new Job(history.ForRun());
                            jobs.Add(run.Id, job);
                            if (restoring)
                            {
                                log.Write(Operation.Restored, run);
                            }
                        }

                        if (busy.Contains(run.Id))
                        {
                            if (run.Cancelling && job.Download != null)
                            {
                                await job.Download.CancelAsync();
                            }
                            continue;
                        }

                        if (!run.Cancelling && (run.RetryAt > DateTimeOffset.UtcNow || run.Preparation?.Retry == true))
                        {
                            continue;
                        }

                        job.Download?.Dispose();
                        job.Download = run.Session == null && !run.Cancelling
                            ? CancellationTokenSource.CreateLinkedTokenSource(stoppingToken) : null;
                        var token = job.Download?.Token ?? stoppingToken;
                        job.Work = Advance(job, run, token);
                    }

                    restoring = false;
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    log.Write(Operation.Retry, level: LogEventLevel.Warning, error: ex);
                }

                await Task.Delay(options.Poll, stoppingToken);
            }
        }
        finally
        {
            await Task.WhenAll(jobs.Values.Select(j => j.Work));
            foreach (var job in jobs.Values)
            {
                job.Dispose();
            }
        }
    }

    private async Task Advance(Job job, Research run, CancellationToken token)
    {
        using var span = log.Start(Operation.Poll, run, LogEventLevel.Debug);
        try
        {
            try
            {
                var next = await Step(run, job.Loader, token);
                if (next == run)
                {
                    return;
                }
                if (await operations.Run(store => store.Change(run, next, token)) is not { } saved)
                {
                    // Версия изменилась. Восстановим очередь по сохранённым свечам.
                    job.Loader = history.ForRun();
                    return;
                }

                var operation = saved.State switch
                {
                    ResearchStatus.Error or ResearchStatus.MissingData => Operation.Failed,
                    ResearchStatus.Cancelled => Operation.Cancel,
                    ResearchStatus.Recovery => Operation.Retry,
                    _ when run.State == ResearchStatus.Recovery => Operation.Recovery,
                    _ when run.DataVersion == null && saved.DataVersion != null => Operation.HistoryReady,
                    _ => Operation.Transition,
                };
                span.Finish(operation, saved, operation switch
                {
                    Operation.Failed => LogEventLevel.Error,
                    Operation.Retry => LogEventLevel.Warning,
                    _ => LogEventLevel.Information,
                });
            }
            // Ошибка записи не подтверждает остановку координатора.
            // До подтверждения сохраняем блокировку запуска и ожидание отмены.
            catch (Exception error) when (run.Session == null && !run.Cancelling && PostgresConnection.NoSpace(error))
            {
                if (await operations.Run(store => store.Change(run, history.DiskFull(run), token)) is { } saved)
                {
                    span.Finish(Operation.Failed, saved, LogEventLevel.Error);
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            job.Loader = history.ForRun();
        }
        catch (Exception ex)
        {
            job.Loader = history.ForRun();
            span.Finish(Operation.Retry, run, LogEventLevel.Warning, error: ex);
        }
    }

    private async Task<Research> Step(Research run, HistoryDownload loader, CancellationToken token)
    {
        if (run.SearchState != null)
        {
            return await search.Step(run, token);
        }
        if (run.Session == null)
        {
            if (run.Cancelling)
            {
                return run.Finish(ResearchStatus.Cancelled);
            }

            if (run.DataVersion != null)
            {
                if (run.ApiVersion != ResearchContract.ApiVersion)
                {
                    return run.Finish(ResearchStatus.Error, "Несовместимая версия API. Начните новый запуск.");
                }
                if (run.Comparison == null)
                {
                    return ComparisonPolicy.Pin(run, structure, DateTimeOffset.UtcNow);
                }
                return await market.Load(run, token, loader.Pages);
            }

            return await loader.Step(run, token);
        }

        var result = await coordinator.Poll(run, token);
        return result is { HasSearch: true, State: ResearchStatus.MarketReady, Statistics.State: "accepted" }
            ? result with { SearchState = "{}", Session = null, Active = true, Finished = null,
                State = ResearchStatus.Analysis, Action = "Аналитик формулирует гипотезы" }
            : result;
    }
}
