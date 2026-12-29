using System.Collections.Concurrent;
using System.Text.Json;

namespace Simulator.WebApi.Integrations;

internal static class ResearchMcp
{
    // Состояние попытки устойчиво в PostgreSQL. В пределах процесса повторная доставка
    // ждёт освобождения вычислителя и заново читает журнал без повторного запуска.
    private static readonly ConcurrentDictionary<(string Run, int Generation), TaskCompletionSource> Calculating = new();

    internal static string ContextText(Research run) => ResearchProtocol.ContextText(run);

    internal static async Task<IResult> Invoke(string id, int generation, string session, JsonElement body,
        IResearchJournal store, IResearchNews researchNews, ResearchJournal log, HistoryAccess access, MarketMcp market, CancellationToken token)
    {
        if (body.TryGetProperty("method", out var method) && method.GetString() == "tools/call" &&
            body.TryGetProperty("params", out var parameters) && parameters.TryGetProperty("name", out var name) &&
            name.GetString() is "history" or "market" or "submitMarket" or "events" or "submitEvents" or "technical" or "submitTechnical"
                or "statistics" or "submitStatistics" && body.TryGetProperty("id", out var call) &&
            parameters.TryGetProperty("arguments", out var args))
        {
            if (name.GetString() is "statistics" or "submitStatistics")
            {
                var key = (id, generation);
                var owner = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                while (Calculating.GetOrAdd(key, owner) is { } pending && pending != owner)
                {
                    await pending.Task.WaitAsync(token);
                }
                try
                {
                    return await Dispatch();
                }
                finally
                {
                    Calculating.TryRemove(key, out _);
                    owner.SetResult();
                }
            }
            return await Dispatch();

            async Task<IResult> Dispatch()
            {
                if (await store.Read(id, token) is not { Active: true, Cancelling: false, DataVersion: not null, ContextRead: true } run ||
                    run.Session != session || run.Generation != generation || await store.Access(id, token) == null)
                {
                    return Results.NotFound();
                }

                if (name.GetString() is not ("statistics" or "submitStatistics") && Calculating.ContainsKey((id, generation)))
                {
                    return Results.Conflict();
                }
                if (name.GetString() is "history" or "market" or "events" or "technical" or "statistics")
                {
                    var receipt = new Research.Disclosure(run.Version, DateTimeOffset.UtcNow, generation,
                        name.GetString()!, ResearchProtocol.Hash(args.GetRawText()), run.DataVersion);
                    if (await store.Change(run, run with { Issued = receipt }, token) is not { } recorded)
                    {
                        return Results.Conflict();
                    }
                    run = recorded;
                }
                return name.GetString() == "history" ? await access.Query(run, call, args, token)
                    : await market.Invoke(run, call, name.GetString()!, args, token);
            }
        }

        return await Process(id, generation, session, body, store, researchNews, log, market, 3, token);
    }

    private static async Task<IResult> Process(string id, int generation, string session, JsonElement body,
        IResearchJournal store, IResearchNews researchNews, ResearchJournal log, MarketMcp market, int retries, CancellationToken token)
    {
        var run = await store.Read(id, token);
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
                    new { name = "statistics", description = "After submitTechnical request summary or page by offset. Retry only a stored transient failure.",
                        inputSchema = new { type = "object", properties = new { offset = new { type = "integer", minimum = 0 },
                            attempt = new { type = "integer" }, key = new { type = "string" }, id = new { type = "string" },
                            proposal = new { type = "string" } }, additionalProperties = false } },
                    new { name = "submitStatistics", description = "Return exact manifest and an explanation with supported or exploratory directions",
                        inputSchema = new { type = "object", properties = new { manifest = new { type = "string" },
                            explanation = new { type = "string" }, directions = new { type = "array", items = new { type = "object",
                                properties = new { card = new { type = "integer" }, question = new { type = "string" },
                                    reason = new { type = "string" }, conflicts = new { type = "string" },
                                      limits = new { type = "string" }, revisit = new { type = "string" }, fresh = new { type = "string" } },
                                required = new[] { "card", "question", "reason", "conflicts", "limits", "revisit" }, additionalProperties = false } } },
                            required = new[] { "manifest", "explanation", "directions" }, additionalProperties = false } },
                    new { name = "technical", description = "After submitEvents read summary, or page of technical evidence by scale and offset",
                        inputSchema = new { type = "object", properties = new { scale = new { type = "string" },
                            offset = new { type = "integer", minimum = 0 } }, additionalProperties = false } },
                    new { name = "submitTechnical", description = "Confirm the supported joint conclusion",
                        inputSchema = new { type = "object", properties = new { digest = new { type = "string" },
                            conclusion = new { type = "string" } }, required = new[] { "digest", "conclusion" }, additionalProperties = false } },
                    new { name = "events", description = "Use the exact source IDs and selection from context after market acceptance",
                        inputSchema = new { type = "object", properties = new { selection = new { type = "string" },
                            sources = new { type = "array", uniqueItems = true, items = new { type = "string" } } },
                            required = new[] { "sources", "selection" }, additionalProperties = false } },
                    new { name = "submitEvents", description = "Confirm event assessment",
                        inputSchema = new { type = "object", properties = new { digest = new { type = "string" },
                            conclusion = new { type = "string" } }, required = new[] { "digest", "conclusion" }, additionalProperties = false } },
                    new { name = "market", description = "Read frozen market statistics after progress",
                        inputSchema = new { type = "object", properties = new { }, additionalProperties = false } },
                    new { name = "submitMarket", description = "Submit interpretations as key:verdict for all market cells",
                        inputSchema = new { type = "object", properties = new
                        {
                            digest = new { type = "string" },
                            choices = new { type = "array", items = new { type = "string" } },
                        }, required = new[] { "digest", "choices" }, additionalProperties = false } },
                    new { name = "history", description = "Monthly coverage or closed bars. Times ISO with offset. Repeat filters with cursor.",
                        inputSchema = new { type = "object", properties = new
                        {
                            symbol = new { type = "string" }, scale = new { type = "string", @enum = new[] { "month", "M1", "H1", "D1" } },
                            from = new { type = "string" }, to = new { type = "string" }, decision = new { type = "string" },
                            cursor = new { type = "string" },
                        }, additionalProperties = false } },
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
        var hash = ResearchProtocol.Hash(context);
        string text;
        if (name == ResearchContract.Context)
        {
            if (!run.ContextRead && await store.Change(run, run with { ContextRead = true }, token) == null)
            {
                return retries == 0 ? Error(-32001) : await Process(id, generation, session, body, store, researchNews, log, market, retries - 1, token);
            }

            var pinned = run.Sequence == 2 ? await researchNews.News(id, token) : null;
            var selection = pinned == null && run.Sequence == 2 && run.MarketDigest != null
                ? (await researchNews.RequestAsync(id, token))?.Selection ?? await market.SelectionAsync(run, token) : null;
            var saved = pinned?.Sources.Split(',', StringSplitOptions.RemoveEmptyEntries);
            text = JsonSerializer.Serialize(new
            {
                context = run.Context(), contextHash = hash, pinnedSources = saved,
                sources = saved ?? selection?.Channels.Select(x => x.Id).ToArray(),
                selection = pinned == null ? selection?.Key(run.Id, run.MarketDigest!) : MarketMcp.PinnedSelection(pinned),
                roles = pinned == null ? selection?.Channels.Select(NewsAnalysis.SourceRole.Of).ToArray()
                    : pinned.ReadReport().Roles,
                acceptedExplanation = run.NewsConclusion,
            }, ResearchProtocol.Json);
        }
        else if (name == ResearchContract.Progress && run.ContextRead &&
            parameters.TryGetProperty("arguments", out var fields) &&
            fields.TryGetProperty(ResearchContract.ContextHash, out var digest) && digest.GetString() == hash &&
            fields.TryGetProperty("message", out var action) && action.GetString() == ResearchContract.Confirmed)
        {
            if (run.Sequence == 0 && await store.Change(run, run with
            {
                Sequence = 1, Stage = 0, Action = action.GetString(), Reason = null, State = ResearchStatus.Analysis,
            }, token) == null)
            {
                return retries == 0 ? Error(-32001) : await Process(id, generation, session, body, store, researchNews, log, market, retries - 1, token);
            }

            text = "1";
        }
        else
        {
            return Error(-32602);
        }

        log.Write(name == ResearchContract.Context ? Operation.McpContext : Operation.McpProgress, run);
        return Reply(new { content = new[] { new { type = "text", text } } });
    }
}
