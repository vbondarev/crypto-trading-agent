using Microsoft.AspNetCore.SignalR;

namespace Simulator.WebApi.Background;

internal sealed class ResearchWorker(ResearchStore store, History history, Instructions instructions,
    IHubContext<ResearchHub> hub, IHttpClientFactory clients, ILogger<ResearchWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        long sent = 0;
        using var client = clients.CreateClient("coordinator");
        while (!stoppingToken.IsCancellationRequested)
        {
            await Task.Delay(500, stoppingToken);
            string? researchId = null;
            try
            {
                if (store.Read() is not { } run)
                {
                    continue;
                }

                researchId = run.Id;
                if (sent < run.Version)
                {
                    await hub.Clients.All.SendAsync(ResearchContract.Snapshot, run, stoppingToken);
                    sent = run.Version;
                }

                if (run.Active && (run.Cancelling || run.RetryAt is null || run.RetryAt <= DateTimeOffset.UtcNow))
                {
                    var next = await Step(run, client, stoppingToken);
                    if (next != run && store.Change(run, next) is { } saved)
                    {
                        log.LogInformation("Research {Id} v{Version} {State}", saved.Id, saved.Version, saved.State);
                    }
                }
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                log.LogError("Research {Id} poll failed: {Type}", researchId, ex.GetType().Name);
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

            return run.DataVersion == null ? history.Prepare(run, token) : run with { Session = Guid.NewGuid().ToString("N") };
        }

        try
        {
            if (!run.Cancelling && run.ApiVersion != ResearchContract.ApiVersion)
            {
                return run.Finish(ResearchStatus.Error, "Несовместимая версия API. Начните новый запуск.");
            }

            var path = $"sessions/{run.Id}/{run.Generation}/{run.Session}";
            using var response = run.Cancelling ? await client.DeleteAsync(path, token) : await client.GetAsync($"{path}?confirmed={run.Sequence == 1}", token);
            CoordinatorState? status;
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound && !run.Cancelling)
            {
                if (run.Sequence > 0)
                {
                    return run.Finish(ResearchStatus.Checked);
                }

                string bundle;
                try
                {
                    bundle = instructions.Read(run.InstructionVersion);
                }
                catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
                {
                    return run.Finish(ResearchStatus.Error, "Комплект инструкций недоступен. Начните новый запуск.");
                }

                using var start = await client.PostAsJsonAsync(path, new { run, bundle }, token);
                start.EnsureSuccessStatusCode();
                status = await start.Content.ReadFromJsonAsync<CoordinatorState>(token);
            }
            else
            {
                response.EnsureSuccessStatusCode();
                status = await response.Content.ReadFromJsonAsync<CoordinatorState>(token);
            }

            return ResearchTransitions.Transition(run, status!);
        }
        catch (Exception e) when (!token.IsCancellationRequested && e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            log.LogWarning("Research {Id} coordinator poll failed: {Type}", run.Id, e.GetType().Name);
            return run with { State = ResearchStatus.Recovery, Reason = "Нет связи со службой Codex" };
        }
    }
}
