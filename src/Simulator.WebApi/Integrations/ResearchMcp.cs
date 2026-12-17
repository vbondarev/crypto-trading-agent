using System.Text.Json;

namespace Simulator.WebApi.Integrations;

internal static class ResearchMcp
{
    internal static string ContextText(Research run) => JsonSerializer.Serialize(run.Context(), ResearchStore.Json);

    internal static IResult Invoke(string id, int generation, string session, JsonElement body,
        ResearchStore store, ILogger<Research> log) =>
        Process(id, generation, session, body, store, log, 3);

    private static IResult Process(string id, int generation, string session, JsonElement body,
        ResearchStore store, ILogger<Research> log, int retries)
    {
        var run = store.Read(id);
        if (run is not { Active: true, Cancelling: false, DataVersion: not null } ||
            run.Session != session || run.Generation != generation)
        {
            return Results.NotFound();
        }

        if (!body.TryGetProperty("id", out var call))
        {
            return Results.Accepted();
        }

        IResult Reply(object result) => Results.Json(new { jsonrpc = ResearchContract.JsonRpc, id = call, result });
        IResult Error(int code) => Results.Json(new { jsonrpc = ResearchContract.JsonRpc, id = call, error = new { code, message = "Rejected" } });
        var method = body.GetProperty("method").GetString();
        if (method == "initialize")
        {
            return Reply(new
            {
                protocolVersion = body.GetProperty("params").GetProperty("protocolVersion").GetString(),
                capabilities = new { tools = new { } },
                serverInfo = new { name = "research", version = "1.0" },
            });
        }

        if (method == "ping")
        {
            return Reply(new { });
        }

        if (method == "tools/list")
        {
            return Reply(new
            {
                tools = new object[]
                {
                    new { name = ResearchContract.Context, description = "Read frozen launch conditions and digest",
                        inputSchema = new { type = "object", properties = new { }, additionalProperties = false } },
                    new { name = ResearchContract.Progress, description = "Confirm matching context once",
                        inputSchema = new { type = "object", properties = new { contextHash = new { type = "string" },
                            message = new { type = "string" } }, required = new[] { ResearchContract.ContextHash, "message" }, additionalProperties = false } },
                },
            });
        }

        if (method != "tools/call")
        {
            return Error(-32601);
        }

        var parameters = body.GetProperty("params");
        var name = parameters.GetProperty("name").GetString();
        var context = ContextText(run);
        var hash = ResearchStore.Hash(context);
        string text;
        if (name == ResearchContract.Context)
        {
            if (!run.ContextRead && store.Change(run, run with { ContextRead = true }) == null)
            {
                return retries == 0 ? Error(-32001) : Process(id, generation, session, body, store, log, retries - 1);
            }

            text = JsonSerializer.Serialize(new { context = run.Context(), contextHash = hash }, ResearchStore.Json);
        }
        else if (name == ResearchContract.Progress && run.ContextRead &&
            parameters.TryGetProperty("arguments", out var fields) &&
            fields.TryGetProperty(ResearchContract.ContextHash, out var digest) && digest.GetString() == hash &&
            fields.TryGetProperty("message", out var action) && action.GetString() == ResearchContract.Confirmed)
        {
            if (run.Sequence == 0 && store.Change(run, run with
            {
                Sequence = 1, Action = action.GetString(), Reason = null, State = ResearchStatus.Starting,
            }) == null)
            {
                return retries == 0 ? Error(-32001) : Process(id, generation, session, body, store, log, retries - 1);
            }

            text = "1";
        }
        else
        {
            return Error(-32602);
        }

        log.LogInformation("Research {Id} generation {Generation} MCP {Tool} accepted", id, generation, name);
        return Reply(new { content = new[] { new { type = "text", text } } });
    }
}
