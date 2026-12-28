namespace Simulator.WebApi.Integrations;

internal sealed class CoordinatorClient(BrowserSessions sessions, ScopedOperation<IResearchJournal> operations, IInstructions instructions,
    IHttpClientFactory clients, ResearchJournal log)
{
    public async Task<Research> Poll(Research run, CancellationToken token)
    {
        using var client = clients.CreateClient("coordinator");
        client.DefaultRequestHeaders.Add(JournalExtensions.Header, run.OriginalTraceId ?? run.Id);
        try
        {
            if (!run.Cancelling && run.ApiVersion != ResearchContract.ApiVersion)
            {
                return run.Finish(ResearchStatus.Error, "Несовместимая версия API. Начните новый запуск.");
            }

            var path = $"sessions/{run.Id}/{run.Generation}/{run.Session}";
            var accepted = run.Statistics is { State: "accepted", Verdict: not null };
            using var response = run.Cancelling ? await client.DeleteAsync(path, token) : await client.GetAsync($"{path}?confirmed={accepted}", token);
            CoordinatorState? status;
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound && !run.Cancelling)
            {
                // Для уже начатого хода 404 после рынка означает потерянную сессию.
                // Сначала отзываем старый ключ в журнале. Следующий опрос запустит новый ход.
                if (run.Sequence == 2 && run.ContextRead)
                {
                    return ResearchTransitions.Transition(run, new(CoordinatorStatus.Lost));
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

                var access = await operations.Run(store => store.Access(run.Id, token));
                if (access == null || sessions.Profile(access.Value.Owner, access.Value.Profile) is not { } profile)
                {
                    return ResearchTransitions.Transition(run, new(CoordinatorStatus.Login));
                }

                log.Write(Operation.CoordinatorRequested, run);
                using var start = await client.PostAsJsonAsync(path, new Launch(run with { Statistics = null }, bundle, access.Value.Owner, profile), token);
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
                await sessions.Revoke(expired);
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
