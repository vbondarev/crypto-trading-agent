using System.Text.Json;
using Incursa.OpenAI.Codex;

namespace Simulator.WebApi.Integrations;

internal sealed class CodexService(ILogger<CodexService> log, IHttpClientFactory clients) : IAsyncDisposable
{
    private readonly SemaphoreSlim gate = new(1);
    private readonly bool simulated = Environment.GetEnvironmentVariable("CODEX_SIMULATION") == "1";
    private readonly HashSet<string> revoked = [];
    private readonly CodexClient client = new(new CodexClientOptions
    {
        BackendSelection = CodexBackendSelection.AppServer,
        RawConfigOverrides = ["forced_login_method=\"chatgpt\"", "approval_policy=\"never\"", "sandbox_mode=\"read-only\"",
            "web_search=\"disabled\"", "features.shell_tool=false", "features.multi_agent=false"],
    });
    private Task<CoordinatorState>? task;
    private CancellationTokenSource? cancel;
    private string? current;
    private DateTimeOffset retry;
    private Launch? launch;

    public async Task InitializeAsync()
    {
        if (!simulated)
        {
            await client.InitializeAsync();
        }
    }

    public async Task<IResult> Handle(string id, int generation, string session, Launch? start, bool stop)
    {
        await gate.WaitAsync();
        try
        {
            var key = $"{id}/{generation}/{session}";
            if (stop)
            {
                revoked.Add(key);
                if (current == key && task is { IsCompleted: false })
                {
                    cancel!.Cancel();
                    return Results.Ok(new CoordinatorState(CoordinatorStatus.Stopping));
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

                if (task is { IsCompleted: false } || start.Run.Id != id || start.Run.Session != session ||
                    start.Run.Generation != generation || ResearchStore.Hash(start.Bundle) != start.Run.InstructionVersion)
                {
                    return Results.Conflict();
                }

                current = key;
                launch = start;
                task = null;
            }

            if (task is { IsCompleted: true })
            {
                var state = await task;
                if (state.Status is not (CoordinatorStatus.Login or CoordinatorStatus.Limit or CoordinatorStatus.Retry) || DateTimeOffset.UtcNow < retry)
                {
                    return Results.Ok(state);
                }

                task = null;
            }

            if (task == null)
            {
                cancel?.Dispose();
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
        try
        {
            var url = $"http://web:8081/mcp/{key}";
            if (simulated)
            {
                return await Simulate(input.Run, url, token);
            }

            var account = await client.GetAccountAsync(true, token);
            if (!string.Equals(account.Account?.Type, "chatgpt", StringComparison.OrdinalIgnoreCase))
            {
                return new(CoordinatorStatus.Login);
            }

            var options = new CodexThreadOptions
            {
                Sandbox = new CodexReadOnlySandboxPolicy(),
                SkipGitRepoCheck = true,
                Config = new CodexConfigObject
                {
                    Values = new Dictionary<string, CodexConfigValue>
                    {
                        ["mcp_servers.research.url"] = new CodexConfigStringValue(url),
                        ["mcp_servers.research.tools.context.approval_mode"] = new CodexConfigStringValue("approve"),
                        ["mcp_servers.research.tools.progress.approval_mode"] = new CodexConfigStringValue("approve"),
                    },
                },
                DeveloperInstructions = "Только проверка запуска по web-api.md. Никаких других операций. " + input.Bundle,
            };
            var file = Path.Combine(Environment.GetEnvironmentVariable("CODEX_HOME")!, ResearchStore.Hash(key) + ".thread");
            CodexThread thread;
            if (File.Exists(file))
            {
                try
                {
                    thread = await client.ResumeThreadAsync(await File.ReadAllTextAsync(file, token), options, token);
                }
                catch (CodexInvalidRequestException)
                {
                    return new(CoordinatorStatus.Lost);
                }
            }
            else
            {
                thread = await client.StartThreadAsync(options, token);
                await File.WriteAllTextAsync(file, thread.Id, token);
            }

            var turn = await thread.StartTurnAsync("Проверь запуск через context и progress. " + ResearchMcp.ContextText(input.Run),
                cancellationToken: CancellationToken.None);
            var completion = turn.RunToResultAsync(CancellationToken.None);
            if (await Task.WhenAny(completion, Task.Delay(Timeout.Infinite, token)) != completion)
            {
                await turn.InterruptAsync(CancellationToken.None);
            }

            await completion;
            return new(CoordinatorStatus.Done);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return new(CoordinatorStatus.Stopped);
        }
        catch (Exception ex)
        {
            log.LogWarning("Research {Id} Codex {Type}", input.Run.Id, ex.GetType().Name);
            if (ex.Message.Contains("usage limit", StringComparison.OrdinalIgnoreCase))
            {
                return new(CoordinatorStatus.Limit);
            }

            return new(ex is CodexTransportClosedException or HttpRequestException ? CoordinatorStatus.Retry : CoordinatorStatus.Failed);
        }
        finally
        {
            retry = DateTimeOffset.UtcNow.AddSeconds(simulated ? 2 : 30);
        }
    }

    private async Task<CoordinatorState> Simulate(Research run, string url, CancellationToken token)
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

        var scenario = File.Exists("/tmp/scenario") ? (await File.ReadAllTextAsync("/tmp/scenario", token)).Trim() : "";
        if (Enum.TryParse<CoordinatorStatus>(scenario, true, out var simulatedStatus) && simulatedStatus is CoordinatorStatus.Limit or CoordinatorStatus.Login or CoordinatorStatus.Lost)
        {
            return new(simulatedStatus);
        }

        var context = JsonSerializer.Deserialize<JsonElement>(await Call(ResearchContract.Context, new { }));
        if (scenario == "mismatch" || context.GetProperty(ResearchContract.ContextHash).GetString() != ResearchStore.Hash(ResearchMcp.ContextText(run)))
        {
            return new(CoordinatorStatus.Failed);
        }

        await Task.Delay(scenario == "hold" ? 60000 : 1500, token);
        await Call(ResearchContract.Progress, new { contextHash = context.GetProperty(ResearchContract.ContextHash), message = ResearchContract.Confirmed });
        await Task.Delay(1200, token);
        return new(CoordinatorStatus.Done);
    }

    public async ValueTask DisposeAsync()
    {
        cancel?.Cancel();
        await client.DisposeAsync();
        cancel?.Dispose();
        gate.Dispose();
    }
}
