using Microsoft.AspNetCore.SignalR;

namespace Simulator.WebApi.Background;

internal sealed class ResearchWorker(BrowserSessions sessions, IResearchStore store, HistoryLoader history, MarketSource market, IInstructions instructions,
    IHubContext<ResearchHub> hub, IHttpClientFactory clients, ResearchJournal log, DeliveryReceipts receipts, ResearchWorkerOptions options) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        long sent = 0;
        var resumed = store.Read() is { Active: true } pending ? pending.Id : null;
        using var client = clients.CreateClient("coordinator");
        while (!stoppingToken.IsCancellationRequested)
        {
            await Task.Delay(options.Poll, stoppingToken);
            Research? current = null;
            using var span = log.Begin(Operation.Poll);
            try
            {
                if (store.Read() is not { } run || store.Access(run.Id) is not { } access)
                {
                    continue;
                }

                current = run;
                client.DefaultRequestHeaders.Remove(JournalExtensions.Header);
                client.DefaultRequestHeaders.Add(JournalExtensions.Header, run.OriginalTraceId ?? run.Id);
                log.Write(Operation.Poll, run, LogEventLevel.Debug);
                if (sent < run.Version)
                {
                    if (sent == 0 && run.Id == resumed)
                    {
                        log.Write(Operation.Restored, run);
                    }

                    await receipts.SendAsync(hub.Clients.Groups(sessions.Groups(access.Owner)), run, stoppingToken);
                    sent = run.Version;
                }

                if (run.Active && (run.Cancelling || run.RetryAt is null || run.RetryAt <= DateTimeOffset.UtcNow))
                {
                    var next = await Step(run, client, stoppingToken);
                    if (next != run && store.Change(run, next) is { } saved)
                    {
                        var operation = saved.State switch
                        {
                            ResearchStatus.Error or ResearchStatus.MissingData => Operation.Failed,
                            ResearchStatus.Cancelled => Operation.Cancel,
                            ResearchStatus.Recovery => Operation.Retry,
                            _ when run.State == ResearchStatus.Recovery => Operation.Recovery,
                            _ when run.DataVersion == null && saved.DataVersion != null => Operation.HistoryReady,
                            _ => Operation.Transition,
                        };
                        log.Write(operation, saved, operation switch
                        {
                            Operation.Failed => LogEventLevel.Error,
                            Operation.Retry => LogEventLevel.Warning,
                            _ => LogEventLevel.Information,
                        });
                    }
                }
            }
            catch (Microsoft.Data.Sqlite.SqliteException ex) when (ex.SqliteErrorCode == 13 && current is { Active: true })
            {
                var failure = history.DiskFull(current);
                try
                {
                    if (store.Change(current, failure) is { } saved)
                    {
                        log.Write(Operation.Failed, saved, LogEventLevel.Error);
                    }
                }
                catch (Microsoft.Data.Sqlite.SqliteException retry) when (retry.SqliteErrorCode == 13)
                {
                    log.Write(Operation.Retry, current, LogEventLevel.Warning, error: retry);
                }
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                log.Write(Operation.Retry, current, LogEventLevel.Warning, error: ex);
            }
        }
    }

    private async Task<Research> Step(Research run, HttpClient client, CancellationToken token)
    {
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
                return await market.Load(run, token);
            }

            log.Write(Operation.PrepareHistory, run);
            return await history.Step(run, token);
        }

        try
        {
            if (!run.Cancelling && run.ApiVersion != ResearchContract.ApiVersion)
            {
                return run.Finish(ResearchStatus.Error, "Несовместимая версия API. Начните новый запуск.");
            }

            var path = $"sessions/{run.Id}/{run.Generation}/{run.Session}";
            using var response = run.Cancelling ? await client.DeleteAsync(path, token) : await client.GetAsync($"{path}?confirmed={run.Sequence == 2}", token);
            CoordinatorState? status;
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound && !run.Cancelling)
            {
                if (run.Sequence == 2)
                {
                    return run.Finish(ResearchStatus.Error, "Нет подтверждения завершения хода координатора. Начните новый запуск.");
                }

                string bundle;
                try
                {
                    bundle = await instructions.ReadAsync(run.InstructionVersion, token);
                }
                catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
                {
                    return run.Finish(ResearchStatus.Error, "Комплект инструкций недоступен. Начните новый запуск.");
                }

                var access = store.Access(run.Id);
                if (access == null || sessions.Profile(access.Value.Owner, access.Value.Profile) is not { } profile)
                {
                    return ResearchTransitions.Transition(run, new(CoordinatorStatus.Login));
                }

                log.Write(Operation.CoordinatorRequested, run);
                using var start = await client.PostAsJsonAsync(path, new Launch(run, bundle, access.Value.Owner, profile), token);
                start.EnsureSuccessStatusCode();
                status = await start.Content.ReadFromJsonAsync<CoordinatorState>(token);
            }
            else
            {
                response.EnsureSuccessStatusCode();
                status = await response.Content.ReadFromJsonAsync<CoordinatorState>(token);
            }

            if (status is { Status: CoordinatorStatus.Login, ExpiredProfile: { } expired })
            {
                sessions.Revoke(expired);
            }

            if (status?.Status is CoordinatorStatus.Login or CoordinatorStatus.Limit or CoordinatorStatus.Retry or CoordinatorStatus.Lost)
            {
                log.Write(Operation.CodexUnavailable, run, LogEventLevel.Warning, coordinatorStatus: status.Status);
            }

            return ResearchTransitions.Transition(run, status!);
        }
        catch (Exception e) when (!token.IsCancellationRequested && e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            log.Write(Operation.CoordinatorUnavailable, run, LogEventLevel.Warning, error: e);
            return run with { State = ResearchStatus.Recovery, Reason = "Нет связи со службой Codex" };
        }
    }
}
