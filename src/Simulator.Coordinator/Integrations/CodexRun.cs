using System.Text.Json;
using Incursa.OpenAI.Codex;

namespace Simulator.Coordinator.Integrations;

internal sealed class CodexRun(ProfileDirectory profiles, ResearchJournal log, IHttpClientFactory clients, CodexOptions settings) : IAsyncDisposable
{
    private readonly SemaphoreSlim gate = new(1);
    private readonly HashSet<string> revoked = [];

    private Task<CoordinatorState>? task;
    private CancellationTokenSource? cancel;
    private string? current;
    private DateTimeOffset retry;
    private Launch? launch;
    private int lastGeneration = -1;
    private string? lastKey;

    public async Task<IResult> Handle(string id, int generation, string session, Launch? start, bool stop, bool confirmed, CancellationToken token)
    {
        await gate.WaitAsync(token);
        try
        {
            var key = $"{id}/{generation}/{session}";
            if (stop)
            {
                revoked.Add(key);
                if (current == key && task is { IsCompleted: false })
                {
                    await cancel!.CancelAsync();
                    return Results.Ok(new CoordinatorState(CoordinatorStatus.Stopping));
                }

                if (current == key)
                {
                    task = null;
                    Release();
                }
                return Results.Ok(new CoordinatorState(CoordinatorStatus.Stopped));
            }

            if (revoked.Contains(key))
            {
                return Results.Conflict();
            }

            if (current != key)
            {
                if (start == null)
                {
                    return Results.NotFound();
                }

                if (generation < lastGeneration || (generation == lastGeneration && key != lastKey) ||
                    task is { IsCompleted: false } || start.Run.Id != id || start.Run.Session != session ||
                    start.Run.Generation != generation || ResearchProtocol.Hash(start.Bundle) != start.Run.InstructionVersion)
                {
                    return Results.Conflict();
                }

                lastGeneration = generation;
                lastKey = key;
                current = key;
                launch = start;
                task = null;
            }

            if (task is { IsCompleted: true })
            {
                var state = await task;
                if (confirmed && state.Status is CoordinatorStatus.Stopped or CoordinatorStatus.Stopping)
                {
                    // Принятый итог без завершения хода не подтверждает успех.
                    state = new(CoordinatorStatus.Failed);
                }
                if (state.Status is not (CoordinatorStatus.Login or CoordinatorStatus.Retry or CoordinatorStatus.Limit))
                {
                    task = Task.FromResult(state);
                    Release();
                    return Results.Ok(state);
                }

                if (!settings.Simulated && state.Status == CoordinatorStatus.Login)
                {
                    var expired = launch!.Profile;
                    current = null;
                    Release();
                    return Results.Ok(state with { ExpiredProfile = expired });
                }

                if (DateTimeOffset.UtcNow < retry)
                {
                    return Results.Ok(state);
                }

                task = null;
            }

            if (task == null)
            {
                cancel?.Dispose();
                // Закрытие HTTP-запроса не должно прерывать самостоятельный ход координатора.
                cancel = new();
                task = Execute(launch!, key, cancel.Token);
            }

            return Results.Ok(new CoordinatorState(CoordinatorStatus.Running));
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<CoordinatorState> Execute(Launch input, string key, CancellationToken token)
    {
        using var scope = log.Start(Operation.CodexStarted, input.Run);
        var result = await RunTurn(input, key, token);
        scope.Finish(result.Status switch
        {
            CoordinatorStatus.Done => Operation.CodexFinished,
            CoordinatorStatus.Stopped => Operation.Cancel,
            _ => Operation.CodexUnavailable,
        }, input.Run, result.Status switch
        {
            CoordinatorStatus.Failed => LogEventLevel.Error,
            CoordinatorStatus.Done or CoordinatorStatus.Stopped => LogEventLevel.Information,
            _ => LogEventLevel.Warning,
        }, coordinatorStatus: result.Status);
        return result;
    }

    private async Task<CoordinatorState> RunTurn(Launch input, string key, CancellationToken token)
    {
        var inFlight = false;
        try
        {
            var url = new Uri(settings.Endpoint, $"/mcp/{key}").AbsoluteUri;
            if (settings.Simulated)
            {
                var path = Guid.TryParse(input.Run.Id, out _) && File.Exists("/tmp/scenario-" + input.Run.Id)
                    ? "/tmp/scenario-" + input.Run.Id : "/tmp/scenario";
                var scenario = File.Exists(path) ? (await File.ReadAllTextAsync(path, token)).Trim() : string.Empty;
                try
                {
                    return await Simulate(input.Run, url, scenario, token);
                }
                catch (OperationCanceledException) when (scenario == "interrupt-failure")
                {
                    throw new CodexTransportClosedException();
                }
            }

            var profile = await profiles.Restore(input.Profile, input.Owner, token);
            if (profile == null || await profile.Identity(token) != input.Owner)
            {
                return new(CoordinatorStatus.Login);
            }

            var client = profile.Client;
            if (await Availability(client, token) is { } paused)
            {
                return paused;
            }

            var model = new CoordinatorModel(settings);
            if (!model.Supports(await client.ListModelsAsync(new CodexModelListOptions(), token)))
            {
                return new(CoordinatorStatus.ModelUnavailable);
            }

            var options = model.Thread(url, input.Bundle);
            using var watch = client.ObserveEventsAsync().Subscribe(model);
            var file = Path.Combine(profile.Home, ResearchProtocol.Hash(key) + ".thread");
            CodexThread thread;
            if (File.Exists(file))
            {
                try
                {
                    var expected = await File.ReadAllTextAsync(file, token);
                    thread = await client.ResumeThreadAsync(expected, options, token);
                    if (!CoordinatorModel.MatchesThread(expected, thread.Id))
                    {
                        return new(CoordinatorStatus.ModelUnavailable);
                    }
                }
                catch (CodexInvalidRequestException)
                {
                    return new(CoordinatorStatus.ModelUnavailable);
                }
            }
            else
            {
                thread = await client.StartThreadAsync(options, token);
                if (!CoordinatorModel.MatchesThread(null, thread.Id))
                {
                    return new(CoordinatorStatus.ModelUnavailable);
                }
                await File.WriteAllTextAsync(file, thread.Id, token);
            }

            token.ThrowIfCancellationRequested();
            if (model.Rejected.IsCompleted)
            {
                return new(CoordinatorStatus.ModelUnavailable);
            }
            inFlight = true;
            var request = input.Run.Conclusion == null
                ? "Выполни context, progress, market, submitMarket, повторный context, events, submitEvents, technical, submitTechnical, statistics и submitStatistics по инструкции. "
                : "Технический итог принят. Выполни context и progress, затем восстанови statistics без аргументов. Если accepted=true, заверши ход. Иначе продолжи по инструкции до submitStatistics. ";
            var turn = await thread.StartTurnAsync(request + ResearchProtocol.ContextText(input.Run),
                model.Turn, token);
            // После отмены дожидаемся подтверждения остановки в пределах заданных таймаутов.
            var completion = turn.RunToResultAsync(CancellationToken.None);
            if (await Task.WhenAny(completion, model.Rejected, Task.Delay(Timeout.Infinite, token)) != completion && !completion.IsCompleted)
            {
                await turn.InterruptAsync(CancellationToken.None).WaitAsync(settings.Interrupt, CancellationToken.None);
            }

            var result = await completion.WaitAsync(settings.Completion, CancellationToken.None);
            if (!result.TerminalEventSeen)
            {
                throw new InvalidOperationException();
            }

            inFlight = false;
            if (token.IsCancellationRequested)
            {
                return new(CoordinatorStatus.Stopped);
            }

            if (model.Rejected.IsCompleted || result.ThreadId != thread.Id || result.TurnId != turn.Id)
            {
                return new(CoordinatorStatus.ModelUnavailable);
            }

            if (result.TerminalState == CodexTurnTerminalState.Completed)
            {
                return new(CoordinatorStatus.Done);
            }

            return await Availability(client, token) ?? Failure(result.ErrorMessage);
        }
        catch (Exception ex) when (inFlight || ex is CodexTransportClosedException)
        {
            // Обёртка не может подтвердить остановку операции. Завершаем процесс с PID 1
            // и все дочерние процессы. Подтвердить DELETE сможет только новый контейнер.
            log.Write(Operation.ServiceFailed, input.Run, LogEventLevel.Fatal, error: ex);
            Environment.Exit(75);
            throw;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return new(CoordinatorStatus.Stopped);
        }
        catch (Exception ex)
        {
            return ex is HttpRequestException or TaskCanceledException ? new(CoordinatorStatus.Retry) : Failure(ex.Message);
        }
        finally
        {
            retry = DateTimeOffset.UtcNow.AddSeconds(settings.Simulated ? 2 : 30);
        }
    }

    private static async Task<CoordinatorState?> Availability(CodexClient client, CancellationToken token)
    {
        var account = await client.GetAccountAsync(true, token);
        if (!string.Equals(account.Account?.Type, "chatgpt", StringComparison.OrdinalIgnoreCase))
        {
            return new(CoordinatorStatus.Login);
        }

        var limits = await client.GetAccountRateLimitsAsync(token);
        return limits.RateLimits.Where(rate => rate.LimitId is null or "codex")
            .Select(Limit).FirstOrDefault(state => state != null);
    }

    private static CoordinatorState? Limit(CodexRateLimitSnapshot? snapshot)
    {
        if (snapshot == null)
        {
            return null;
        }

        var windows = new[] { snapshot.Primary, snapshot.Secondary }
            .Where(window => window is { UsedPercent: >= 100 }).ToArray();
        if (windows.Length == 0 && string.IsNullOrEmpty(snapshot.RateLimitReachedType))
        {
            return null;
        }

        var reset = windows.Length > 0 && windows.All(window => window!.ResetsAt > DateTimeOffset.UtcNow)
            ? windows.Max(window => window!.ResetsAt) : null;
        return new(CoordinatorStatus.Limit, reset);
    }

    private static CoordinatorState Failure(string? error)
    {
        if (error?.Contains("usage limit", StringComparison.OrdinalIgnoreCase) == true ||
            error?.Contains("rate_limit", StringComparison.OrdinalIgnoreCase) == true)
        {
            return new(CoordinatorStatus.Limit);
        }

        return new(error?.Contains("unauthorized", StringComparison.OrdinalIgnoreCase) == true
            ? CoordinatorStatus.Login : CoordinatorStatus.Failed);
    }

    private async Task<CoordinatorState> Simulate(Research run, string url, string scenario, CancellationToken token)
    {
        using var http = clients.CreateClient();
        async Task<string> Call(string name, object arguments)
        {
            using var response = await http.PostAsJsonAsync(url, new
            {
                jsonrpc = ResearchContract.JsonRpc, id = 1, method = "tools/call", @params = new { name, arguments },
            }, token);
            response.EnsureSuccessStatusCode();
            var json = await response.Content.ReadFromJsonAsync<JsonElement>(token);
            return json.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!;
        }

        if (scenario is "limit" or "forecast")
        {
            var window = new CodexRateLimitWindow
            {
                UsedPercent = 100,
                ResetsAt = scenario == "forecast" ? DateTimeOffset.UtcNow.AddSeconds(5) : null,
            };
            return Limit(new CodexRateLimitSnapshot { Primary = window })!;
        }

        if (scenario == "lost" && run.Generation > 1)
        {
            scenario = "hold";
        }

        if (Enum.TryParse<CoordinatorStatus>(scenario, true, out var simulatedStatus) &&
            simulatedStatus is CoordinatorStatus.Limit or CoordinatorStatus.Login or CoordinatorStatus.Lost or CoordinatorStatus.Retry)
        {
            return new(simulatedStatus);
        }

        var context = JsonSerializer.Deserialize<JsonElement>(await Call(ResearchContract.Context, new { }));
        if (scenario == "mismatch" || context.GetProperty(ResearchContract.ContextHash).GetString() != ResearchProtocol.Hash(ResearchProtocol.ContextText(run)))
        {
            return new(CoordinatorStatus.Failed);
        }

        await Task.Delay(scenario is "hold" or "interrupt-failure" ? 180000 : 1500, token);
        await Call(ResearchContract.Progress, new { contextHash = context.GetProperty(ResearchContract.ContextHash), message = ResearchContract.Confirmed });
        await Task.Delay(1200, token);
        if (run.Conclusion == null)
        {
            var report = JsonSerializer.Deserialize<JsonElement>(await Call("market", new { }));
            var choices = report.GetProperty("cells").EnumerateArray().Select(c =>
                c.GetProperty("key").GetString() + ":" + (c.GetProperty("count").GetInt32() == 0 ? "empty" : "limited")).ToArray();
            await Call("submitMarket", new { digest = report.GetProperty("digest").GetString(), choices });
            await Task.Delay(1200, token);
            var directory = JsonSerializer.Deserialize<JsonElement>(await Call(ResearchContract.Context, new { }));
            var events = JsonSerializer.Deserialize<JsonElement>(await Call("events", new
            {
                sources = directory.GetProperty("sources"),
                selection = directory.GetProperty("selection"),
            }));
            await Call("submitEvents", new { digest = events.GetProperty("digest").GetString(),
                conclusion = events.GetProperty("count").GetInt32() == 0 ? "insufficient" : "descriptive" });
            var analysis = JsonSerializer.Deserialize<JsonElement>(await Call("technical", new { }));
            await Call("submitTechnical", new { digest = analysis.GetProperty("digest").GetString(),
                conclusion = analysis.GetProperty("conclusion").GetString() });
        }
        var stats = JsonSerializer.Deserialize<JsonElement>(await Call("statistics", new { }));
        while (stats.TryGetProperty("retry", out var retryStatus) && retryStatus.GetBoolean())
        {
            stats = JsonSerializer.Deserialize<JsonElement>(await Call("statistics", new
            {
                id = stats.GetProperty("id"), attempt = stats.GetProperty("attempt"), key = Guid.NewGuid().ToString("N"),
            }));
        }
        if (stats.GetProperty("accepted").GetBoolean())
        {
            return new(CoordinatorStatus.Done);
        }
        if (await Call("submitStatistics", new
        {
            manifest = stats.GetProperty("manifest").GetString(),
            explanation = "Синтетическая проверка. Статистическое преимущество на рынке не установлено.",
            directions = Array.Empty<object>(),
        }) != "accepted")
        {
            return new(CoordinatorStatus.Failed);
        }
        return new(scenario == "failed-after-submit" ? CoordinatorStatus.Failed : CoordinatorStatus.Done);
    }

    private void Release()
    {
        cancel?.Dispose();
        cancel = null;
        launch = null;
    }

    public async ValueTask DisposeAsync()
    {
        if (cancel != null)
        {
            await cancel.CancelAsync();
            if (task != null)
            {
                await task;
            }
        }

        Release();
        gate.Dispose();
    }
}
