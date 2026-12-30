using System.Net;
using System.Text.Json;

namespace Simulator.WebApi.Integrations;

// Один сеанс на чтение. Не переиспользуем cookie и идентификаторы MCP разных пользователей.
internal sealed class VelesMcp(HttpClient client, Func<CancellationToken, Task> authorize)
{
    private int sequence;
    private const string Protocol = "2025-06-18";
    private readonly Dictionary<string, JsonElement> schemas = new(StringComparer.Ordinal);

    internal static HttpMessageHandler Transport() => new HttpClientHandler
    {
        AllowAutoRedirect = false, UseCookies = false, UseProxy = false,
    };

    private async Task<JsonElement> Send(string method, object parameters, CancellationToken token)
    {
        await authorize(token);
        var id = ++sequence;
        var notification = method == "notifications/initialized";
        using var request = new HttpRequestMessage(HttpMethod.Post, client.BaseAddress);
        request.Headers.Accept.ParseAdd("application/json, text/event-stream");
        request.Content = JsonContent.Create<object>(notification
            ? new { jsonrpc = "2.0", method, @params = parameters }
            : new { jsonrpc = "2.0", id, method, @params = parameters });
        using var response = await client.SendAsync(request, token);
        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
        {
            throw new UnauthorizedAccessException();
        }
        response.EnsureSuccessStatusCode();
        await authorize(token);
        if (notification)
        {
            return default;
        }
        if (method == "initialize" && response.Headers.TryGetValues("Mcp-Session-Id", out var sessions))
        {
            client.DefaultRequestHeaders.Add("Mcp-Session-Id", sessions.Single());
        }
        var body = await response.Content.ReadAsStringAsync(token);
        var messages = response.Content.Headers.ContentType?.MediaType == "text/event-stream"
            ? body.ReplaceLineEndings("\n").Split("\n\n").Select(block =>
                string.Join("\n", block.Split('\n').Where(line => line.StartsWith("data:", StringComparison.Ordinal))
                    .Select(line => line[5..]))).Where(s => !string.IsNullOrWhiteSpace(s))
            : [body];
        foreach (var message in messages)
        {
            var json = JsonSerializer.Deserialize<JsonElement>(message);
            if (json.GetProperty("jsonrpc").GetString() == "2.0" && json.TryGetProperty("id", out var key) &&
                key.GetInt32() == id && !json.TryGetProperty("error", out _) && json.TryGetProperty("result", out var result))
            {
                return result;
            }
        }
        throw new InvalidDataException();
    }

    internal async Task Open(CancellationToken token)
    {
        var hello = await Send("initialize", new { protocolVersion = Protocol, capabilities = new { },
            clientInfo = new { name = "research-reader", version = "1" } }, token);
        if (hello.GetProperty("protocolVersion").GetString() != Protocol)
        {
            throw new NotSupportedException();
        }
        client.DefaultRequestHeaders.Add("MCP-Protocol-Version", Protocol);
        await Send("notifications/initialized", new { }, token);
        var seen = new HashSet<string>();
        string? cursor = null;
        do
        {
            var list = await Send("tools/list", cursor == null ? new { } : new { cursor }, token);
            foreach (var item in list.GetProperty("tools").EnumerateArray())
            {
                if (!schemas.TryAdd(item.GetProperty("name").GetString()!, item.GetProperty("inputSchema")))
                {
                    throw new InvalidDataException();
                }
            }
            cursor = list.TryGetProperty("nextCursor", out var next) ? next.GetString() : null;
            if (cursor != null && (!seen.Add(cursor) || cursor.Length == 0))
            {
                throw new InvalidDataException();
            }
        } while (cursor != null);
    }

    internal VelesLimit[] Modes() => schemas.TryGetValue("preview_dca_bot_orders", out var schema)
        ? VelesModes.Parse(schema) : throw new NotSupportedException();

    internal async Task<JsonElement> Read(VelesQuery query, CancellationToken token)
    {
        var (name, args) = query.Operation();
        if (!schemas.TryGetValue(name, out var schema) || schema.GetProperty("type").GetString() != "object")
        {
            throw new NotSupportedException();
        }
        var values = JsonSerializer.SerializeToElement(args);
        if (schema.TryGetProperty("required", out var required) &&
            required.EnumerateArray().Any(k => !values.TryGetProperty(k.GetString()!, out _)) ||
            values.EnumerateObject().Any(p => !schema.TryGetProperty("properties", out var fields) ||
                !fields.TryGetProperty(p.Name, out var field) || field.TryGetProperty("type", out var kind) &&
                kind.GetString() != (p.Value.ValueKind == JsonValueKind.Number ? "integer" : "string")))
        {
            throw new InvalidDataException();
        }
        var answer = await Send("tools/call", new { name, arguments = args }, token);
        if (answer.TryGetProperty("isError", out var error) && error.GetBoolean())
        {
            throw new InvalidDataException();
        }
        if (answer.TryGetProperty("structuredContent", out var data))
        {
            return data;
        }
        var content = answer.GetProperty("content").EnumerateArray().Single();
        return JsonSerializer.Deserialize<JsonElement>(content.GetProperty("text").GetString()!);
    }
}
