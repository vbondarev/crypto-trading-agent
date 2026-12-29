using System.Text.Json;

namespace Simulator.WebApi.Integrations;

internal sealed partial class MarketMcp(NewsSource news, MarketSource source, IResearchReports store, IResearchNews researchNews, ResearchJournal log,
    StructureOptions? structure = null)
{
    internal async Task<IResult> Invoke(Research run, JsonElement call, string tool, JsonElement args, CancellationToken token)
    {
        IResult Error() => Results.Json(new { jsonrpc = ResearchContract.JsonRpc, id = call,
            error = new { code = -32602, message = "Recheck market digest, keys and conclusions" } });
        IResult Reply(string text) => Results.Json(new { jsonrpc = ResearchContract.JsonRpc, id = call,
            result = new { content = new[] { new { type = "text", text } } } });

        if (tool is "statistics" or "submitStatistics")
        {
            var result = await Statistics(run, tool, args, token);
            return result.Error == null ? Reply(result.Text!) : Results.Json(new
            {
                jsonrpc = ResearchContract.JsonRpc, id = call, error = new { code = -32602, message = result.Error },
            });
        }
        if (tool is "technical" or "submitTechnical")
        {
            var response = await Technical(run, tool, args, token);
            return response == null ? Error() : Reply(response);
        }
        if (tool is "events" or "submitEvents")
        {
            var answer = await Events(run, tool, args, token);
            return answer == null ? Error() : Reply(answer);
        }
        if (run.Sequence == 2 && run.MarketDigest != null && tool == "submitMarket" &&
            args.ValueKind == JsonValueKind.Object && args.TryGetProperty("digest", out var retry) && retry.ToString() == run.MarketDigest)
        {
            return Reply("accepted");
        }
        if (run.Sequence is not (1 or 2) || run.ApiVersion != ResearchContract.ApiVersion || args.ValueKind != JsonValueKind.Object)
        {
            return Error();
        }
        var json = await store.Calculation(run.Id, token);
        if (tool == "market" && json == null)
        {
            var calculated = MarketAnalysis.Calculate(run, await source.Inputs(run, token), token);
            json = await store.SaveCalculationAsync(run, JsonSerializer.Serialize(calculated, ResearchProtocol.Json), token);
        }
        if (json == null || await store.Read(run.Id, token) is not { Active: true, Cancelling: false, ContextRead: true } current ||
            current.Generation != run.Generation || current.Session != run.Session || current.Sequence != run.Sequence ||
            current.DataVersion != run.DataVersion || current.ApiVersion != run.ApiVersion ||
            current.InstructionVersion != run.InstructionVersion || current.MethodologyVersion != run.MethodologyVersion)
        {
            return Error();
        }
        var report = JsonSerializer.Deserialize<MarketAnalysis.Report>(json, ResearchProtocol.Json)!;
        var digest = ResearchProtocol.Hash(json);
        if (tool == "market")
        {
            log.Write(Operation.McpMarket, current);
            return Reply(JsonSerializer.Serialize(new
            {
                digest, report.Protocol, report.Version,
                cells = report.Horizons.SelectMany(h => h.Cells).Select(c => new
                {
                    c.Key, c.Btc, c.Eth, c.Count, c.Median, c.Q1, c.Q3,
                    c.Analogs.Limit, c.Analogs.Up, c.Analogs.Down, c.Analogs.Flat, c.Analogs.Unknown,
                }),
            }, ResearchProtocol.Json));
        }
        if (args.EnumerateObject().Count() != 2 || !args.TryGetProperty("digest", out var hash) ||
            hash.ValueKind != JsonValueKind.String || hash.GetString() != digest ||
            !args.TryGetProperty("choices", out var items) || items.ValueKind != JsonValueKind.Array)
        {
            return Error();
        }
        var choices = new Dictionary<string, string>();
        foreach (var entry in items.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.String || entry.GetString()!.Split(':') is not [var key, var value] ||
                !choices.TryAdd(key, value))
            {
                return Error();
            }
        }
        if (MarketInterpretation.Apply(report, choices) is not { } accepted || !await store.AcceptMarket(current, digest, accepted, token))
        {
            return Error();
        }
        log.Write(Operation.McpMarketAccepted, current);
        return Reply("accepted");
    }
}
