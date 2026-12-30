using System.Net.Http.Headers;
using System.Text.Json;

namespace Simulator.WebApi.Integrations;

internal sealed class VelesReader(IHttpClientFactory clients, VelesAccess access, ILogger<VelesReader> log)
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid,
        (string Run, Guid Profile, string Binding, DateTimeOffset Expires)> views = new();

    internal async Task<bool> Current(string id, BrowserSession viewer, Guid ticket, CancellationToken token)
    {
        if (!views.TryGetValue(ticket, out var item) || item.Run != id || viewer.Profile != item.Profile ||
            !viewer.Valid || item.Expires <= DateTimeOffset.UtcNow)
        {
            return false;
        }
        try
        {
            var current = await access.Resolve(viewer.Owner!, viewer.Profile, token);
            return current.Proof.Identity == item.Binding && viewer.Valid;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            return false;
        }
    }

    private VelesObservation Issue(VelesObservation observation, string id, Guid profile, string binding)
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var item in views.Where(v => v.Value.Expires <= now))
        {
            views.TryRemove(item.Key, out _);
        }
        var ticket = Guid.NewGuid();
        views[ticket] = (id, profile, binding, now.AddSeconds(30));
        log.LogInformation("Veles {ResearchId} {ObservationId} {Kind} {Time} {Reproducible}",
            id, ticket, observation.Kind, observation.Retrieved, false);
        return observation with { Ticket = ticket };
    }

    internal async Task<JsonElement> Read(Research run, (string Owner, Guid Profile) viewer, VelesQuery query,
        CancellationToken token, string? binding = null)
    {
        var name = query.Operation().Name;
        log.LogInformation("Veles {ResearchId} {Operation} started", run.Id, name);
        try
        {
            var (proof, credential) = await access.Resolve(viewer.Owner, viewer.Profile, token);
            async Task Check(CancellationToken ct)
            {
                var current = await access.Resolve(viewer.Owner, viewer.Profile, ct);
                if (binding != null && proof.Identity != binding || current.Proof.Identity != proof.Identity || !current.Proof.Permissions.Contains(name))
                {
                    throw new UnauthorizedAccessException();
                }
            }
            using var client = clients.CreateClient("veles");
            client.BaseAddress = proof.Endpoint;
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", credential);
            client.MaxResponseContentBufferSize = 8 * 1024 * 1024;
            var mcp = new VelesMcp(client, Check);
            await mcp.Open(token);
            var result = await mcp.Read(query, token);
            await Check(token);
            log.LogInformation("Veles {ResearchId} {Operation} completed", run.Id, name);
            return query.Kind == "catalog"
                ? JsonSerializer.SerializeToElement(new { conditions = result, modes = mcp.Modes() })
                : result;
        }
        catch (Exception e)
        {
            log.LogWarning("Veles {ResearchId} {Operation} stopped {Cause}", run.Id, name, e.GetType().Name);
            throw;
        }
    }

    internal async Task<VelesObservation?> Observe(Research run, (string Owner, Guid Profile) viewer, VelesQuery query,
        bool compare, CancellationToken token)
    {
        var (proof, _) = await access.Resolve(viewer.Owner, viewer.Profile, token);
        var binding = proof.Identity;
        if (compare && !proof.Permissions.Contains("comparison"))
        {
            throw new UnauthorizedAccessException();
        }

        async Task<bool> Completed()
        {
            if (query.Kind != "statistics")
            {
                return true;
            }
            var test = await Read(run, viewer, new("test", query.Id), token, binding);
            return test.GetProperty("id").GetInt64() == query.Id &&
                test.GetProperty("status").GetString() is "FINISHED" or "COMPLETED";
        }

        if (!await Completed())
        {
            return null;
        }
        var observation = VelesObservation.Create(query, await Read(run, viewer, query, token, binding));
        async Task Verify(bool reread)
        {
            if (reread && VelesObservation.Create(query, await Read(run, viewer, query, token, binding)).Fingerprint != observation.Fingerprint ||
                !await Completed() || (await access.Resolve(viewer.Owner, viewer.Profile, token)).Proof.Identity != binding)
            {
                throw new UnauthorizedAccessException();
            }
        }

        if (!compare)
        {
            await Verify(false);
            return Issue(observation, run.Id, viewer.Profile, binding);
        }
        using var channel = ObservationChannel.Create();
        var task = new ObservationTurn(Guid.NewGuid(), viewer.Profile, viewer.Owner, run.Id,
            JsonSerializer.Serialize(new { observation.Kind, observation.Data }));
        await Verify(true);
        using var result = await channel.PostAsJsonAsync("search/comparison", task, token);
        result.EnsureSuccessStatusCode();
        var reply = await result.Content.ReadFromJsonAsync<ObservationReply>(token);
        if (reply == null || reply.Assignment != task.Assignment)
        {
            throw new InvalidDataException();
        }
        await Verify(true);
        return Issue(observation with { Missing = reply.Missing }, run.Id, viewer.Profile, binding);
    }

    internal static string Failure(Exception e) => e switch
    {
        UnauthorizedAccessException => "Не подтверждены права на данные Veles",
        FileNotFoundException or DirectoryNotFoundException => "Сервисное подключение Veles не настроено",
        NotSupportedException => "Операция MCP Veles недоступна",
        HttpRequestException or OperationCanceledException => "Нет связи с MCP Veles",
        _ => "Неполный ответ или несовместимый формат Veles",
    };
}
