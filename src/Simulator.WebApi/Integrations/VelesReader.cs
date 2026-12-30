using System.Net.Http.Headers;
using System.Text.Json;

namespace Simulator.WebApi.Integrations;

internal sealed class VelesReader(IHttpClientFactory clients, VelesAccess access, ILogger<VelesReader> log)
{
    internal async Task<JsonElement> Read(Research run, (string Owner, Guid Profile) viewer, VelesQuery query,
        CancellationToken token)
    {
        var name = query.Operation().Name;
        log.LogInformation("Veles {ResearchId} {Operation} started", run.Id, name);
        try
        {
            var (proof, credential) = await access.Resolve(viewer.Owner, viewer.Profile, token);
            async Task Check(CancellationToken ct)
            {
                var current = await access.Resolve(viewer.Owner, viewer.Profile, ct);
                if (current.Proof.Identity != proof.Identity || !current.Proof.Permissions.Contains(name))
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
            return result;
        }
        catch (Exception e)
        {
            log.LogWarning("Veles {ResearchId} {Operation} stopped {Cause}", run.Id, name, e.GetType().Name);
            throw;
        }
    }

    internal async Task<string[]> Compare(Research run, (string Owner, Guid Profile) viewer, VelesQuery query,
        VelesObservation observation, CancellationToken token)
    {
        var (proof, _) = await access.Resolve(viewer.Owner, viewer.Profile, token);
        if (!proof.Permissions.Contains("comparison"))
        {
            throw new UnauthorizedAccessException();
        }
        async Task Verify()
        {
            var current = VelesObservation.Create(query, await Read(run, viewer, query, token));
            if (current.Fingerprint != observation.Fingerprint ||
                (await access.Resolve(viewer.Owner, viewer.Profile, token)).Proof.Identity != proof.Identity)
            {
                throw new UnauthorizedAccessException();
            }
        }
        using var channel = ObservationChannel.Create();
        var task = new ObservationTurn(Guid.NewGuid(), viewer.Profile, viewer.Owner, run.Id,
            JsonSerializer.Serialize(new { observation.Kind, observation.Data }));
        await Verify();
        using var result = await channel.PostAsJsonAsync("search/comparison", task, token);
        result.EnsureSuccessStatusCode();
        var reply = await result.Content.ReadFromJsonAsync<ObservationReply>(token);
        if (reply == null || reply.Assignment != task.Assignment)
        {
            throw new InvalidDataException();
        }
        await Verify();
        return reply.Missing;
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
