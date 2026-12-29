using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace Simulator.WebApi.Integrations;

internal sealed partial class MarketMcp
{
    internal static string Pack(string json)
    {
        using var buffer = new MemoryStream();
        using (var stream = new BrotliStream(buffer, CompressionLevel.Fastest, true))
        {
            stream.Write(Encoding.UTF8.GetBytes(json));
        }
        return Convert.ToBase64String(buffer.ToArray());
    }

    internal static HypothesisReport.Result? Stored(Research run)
    {
        if (run.Statistics is not { Payload: { } payload, Digest: { } digest })
        {
            return null;
        }
        using var buffer = new MemoryStream(Convert.FromBase64String(payload));
        using var stream = new BrotliStream(buffer, CompressionMode.Decompress);
        using var reader = new StreamReader(stream);
        var text = reader.ReadToEnd();
        if (ResearchProtocol.Hash(text) != digest)
        {
            return null;
        }
        var result = JsonSerializer.Deserialize<HypothesisReport.Result>(text, ResearchProtocol.Json);
        return result != null && result.Run == run.Id && result.Revision == run.DataVersion &&
            result.Technical == run.TechnicalDigest && result.Settings.Fingerprint == run.Comparison?.Configuration &&
            result.Protocol == HypothesisCatalog.Version && result.Count == result.Counts.Sum() ? result : null;
    }

    private static string Manifest(Research run, HypothesisReport.Result result) => ResearchProtocol.Hash(
        JsonSerializer.Serialize(new { run.Id, run.MarketDigest, run.NewsDigest, run.TechnicalDigest, run.Statistics!.Digest,
            run.DataVersion, run.Comparison, run.Explorations, result.M, result.Counts, result.Mode }, ResearchProtocol.Json));

    private static bool Fields(JsonElement value, params string[] fields) =>
        value.ValueKind == JsonValueKind.Object && value.EnumerateObject().All(p => fields.Contains(p.Name)) &&
        value.EnumerateObject().Select(p => p.Name).Distinct().Count() == value.EnumerateObject().Count();

    private static string? Field(JsonElement value, string name) =>
        value.TryGetProperty(name, out var item) && item.ValueKind == JsonValueKind.String &&
        item.GetString()!.Trim() is { Length: > 0 and <= 2000 } text ? text : null;

    internal static string? Validate(JsonElement input, string manifest, HypothesisReport.Result report)
    {
        if (!Fields(input, "manifest", "explanation", "directions") || Field(input, "manifest") != manifest)
        {
            return "manifest";
        }
        if (Field(input, "explanation") == null)
        {
            return "explanation";
        }
        if (!input.TryGetProperty("directions", out var directions) || directions.ValueKind != JsonValueKind.Array)
        {
            return "directions";
        }
        var alternative = false;
        var supported = false;
        foreach (var direction in directions.EnumerateArray())
        {
            if (!Fields(direction, "card", "question", "reason", "revisit", "conflicts", "limits", "fresh") ||
                !direction.TryGetProperty("card", out var item) || item.ValueKind != JsonValueKind.Number ||
                !item.TryGetInt32(out var id) || id < -1 || id >= report.Count)
            {
                return "directions.card";
            }
            foreach (var field in new[] { "question", "reason", "revisit", "conflicts", "limits" })
            {
                if (Field(direction, field) == null)
                {
                    return "directions." + field;
                }
            }
            var outcome = report.Cards.GetValueOrDefault(id)?.Outcome;
            if (outcome == 2 && (Field(direction, "fresh") is not { } reason || reason == Field(direction, "question")))
            {
                return "directions.fresh";
            }
            if (outcome == 0 && alternative)
            {
                return "directions.priority";
            }
            supported |= outcome == 0;
            alternative |= outcome != 0;
        }
        return report.Counts[0] > 0 && !supported ? "directions.priority" : null;
    }

    private async Task<(string? Text, string? Error)> Statistics(Research run, string tool, JsonElement args, CancellationToken token)
    {
        if (structure == null || run.ApiVersion != ResearchContract.ApiVersion || run.TechnicalDigest == null ||
            run.Sequence != 2 || run.Conclusion == null || run.NewsDigest == null || run.MarketDigest == null ||
            run.Comparison is not { } card || card.Revision != run.DataVersion || args.ValueKind != JsonValueKind.Object)
        {
            return (null, "technical");
        }
        var submit = tool == "submitStatistics";
        var offset = 0;
        if (!submit && (!Fields(args, "offset", "id", "key", "attempt", "proposal") ||
            args.TryGetProperty("offset", out var page) && (page.ValueKind != JsonValueKind.Number || !page.TryGetInt32(out offset) || offset < 0)))
        {
            return (null, "offset");
        }
        var saved = run.Statistics;
        if (!submit && (args.TryGetProperty("key", out _) || args.TryGetProperty("attempt", out _) || args.TryGetProperty("id", out _)))
        {
            if (saved == null || !Fields(args, "key", "attempt", "id") || Field(args, "key") is not { } key ||
                Field(args, "id") != saved.Id || !args.TryGetProperty("attempt", out var previous) ||
                previous.ValueKind != JsonValueKind.Number || !previous.TryGetInt32(out var attempt) || attempt is < 1 or > 2)
            {
                return (null, "attempt");
            }
            var accepted = Array.IndexOf(saved.Keys, key);
            if (accepted >= 0)
            {
                if (accepted != attempt)
                {
                    return (null, "attempt");
                }
                if (accepted + 1 < saved.Attempt)
                {
                    // Возвращаем именно номер, закреплённый за этим ключом.
                    return (JsonSerializer.Serialize(new { saved.Id, attempt = accepted + 1, currentAttempt = saved.Attempt,
                        replayed = true }, ResearchProtocol.Json), null);
                }
                if (saved.State == "retry")
                {
                    return (RetryMessage(saved), null);
                }
            }
            else if (saved.State != "retry" || attempt != saved.Attempt)
            {
                return (null, "attempt");
            }
        }
        if (!submit && args.TryGetProperty("proposal", out _))
        {
            if (saved?.Verdict != null || args.EnumerateObject().Count() != 1 || Field(args, "proposal") is not { } proposal)
            {
                return (null, "proposal");
            }
            var request = JsonSerializer.Serialize(new { parent = ResearchProtocol.Hash(card.Request), proposal,
                mode = "Разведочный", reason = "После раскрытия, повторная проверка не выполнялась" }, ResearchProtocol.Json);
            var proposals = run.Explorations ?? [];
            if (!proposals.Any(c => c.Request == request))
            {
                var late = new ComparisonCard(DateTimeOffset.UtcNow, request, card.Configuration, card.Revision, true);
                if (await store.Change(run, run with { Explorations = [.. proposals, late] }, token) is not { } updated)
                {
                    return (null, "version");
                }
                run = updated;
            }
        }
        if (!submit && saved?.Payload == null)
        {
            if (card.Configuration != structure.Fingerprint)
            {
                return (null, "configuration");
            }
            // После обрыва HTTP или остановки процесса запись running остаётся на месте.
            // Здесь у запроса уже исключительный доступ к расчёту этого поколения.
            var next = saved?.State == "running" && saved.Generation == run.Generation ? saved : Begin(run, args);
            if (next == null)
            {
                return saved?.State == "retry" && !args.TryGetProperty("key", out _)
                    ? (RetryMessage(saved), null) : (null, "attempt");
            }
            var active = await store.Change(run, run with { Statistics = next, Stage = 3, Done = 0, Total = 2,
                Action = "Проверка рыночных гипотез" }, token);
            if (active == null)
            {
                return (null, "version");
            }
            log.Write(Operation.StatisticsStarted, active);
            try
            {
                var text = await store.Technical(run.Id, run.TechnicalDigest!, token);
                var newsRow = await researchNews.News(run.Id, token);
                if (text == null || newsRow is not { IsIntact: true } || Fingerprint(newsRow.ReadReport()) != run.NewsDigest ||
                    TechnicalReport.Decode(text) is not { Episodes: { } events, Utility: { } study } technical ||
                    technical.Structure.Run != run.Id || technical.Structure.Configuration != card.Configuration ||
                    technical.Structure.Revision != run.DataVersion || study.Card != card || technical.Conclusion != run.Conclusion)
                {
                    throw new InvalidDataException();
                }
                var report = HypothesisReport.Evaluate(active, study, technical.Structure, events, newsRow.ReadReport(), structure, token);
                var json = JsonSerializer.Serialize(report, ResearchProtocol.Json);
                saved = next with { State = "calculated", Payload = Pack(json), Digest = ResearchProtocol.Hash(json) };
                if (await store.Change(active, active with { Statistics = saved, Done = 1, Action = "Вывод координатора" }, token)
                    is not { } calculated)
                {
                    log.Write(Operation.StatisticsCancelled, active);
                    return (null, "version");
                }
                run = calculated;
                log.Write(Operation.StatisticsCalculated, run);
            }
            catch (OperationCanceledException)
            {
                // Отмена транспорта не подтверждает временный отказ. Принятая в журнале
                // отмена самого исследования отдельно исключает запись и возобновление.
                log.Write(Operation.StatisticsCancelled, active);
                throw;
            }
            catch (Exception ex)
            {
                var temporary = ex is TimeoutException or System.Data.Common.DbException { IsTransient: true };
                var retry = temporary && next.Attempt < 3;
                var failure = next with { State = retry ? "retry" : "failed", Failure = temporary ? "Временный отказ" : "Ошибка статистики" };
                var pending = active with { Statistics = failure, Action = failure.Failure };
                var recorded = await store.Change(active, retry ? pending : pending.Finish(ResearchStatus.Error, failure.Failure), CancellationToken.None);
                log.Write(recorded == null ? Operation.StatisticsCancelled : Operation.StatisticsFailed, active);
                return recorded != null && retry ? (RetryMessage(failure), null) : (null, "statistics");
            }
        }
        if (saved == null || Stored(run) is not { } result ||
            await store.Read(run.Id, token) is not { Active: true, Cancelling: false } current ||
            current.Version != run.Version || current.Session != run.Session || current.Generation != run.Generation)
        {
            return (null, "version");
        }
        var manifest = Manifest(run, result);
        if (submit)
        {
            if (Validate(args, manifest, result) is { } problem)
            {
                return (null, problem);
            }
            var submission = ResearchProtocol.Hash(args.GetRawText());
            if (saved.Verdict != null)
            {
                return saved.Submission == submission ? ("accepted", null) : (null, "submission");
            }
            var verdict = JsonSerializer.Serialize(new { manifest, run.MarketDigest, run.NewsDigest, run.TechnicalDigest,
                saved.Digest, result.Counts, result.Mode, explanation = Field(args, "explanation"),
                directions = args.GetProperty("directions").EnumerateArray().Select((d, index) =>
                {
                    var cardId = d.GetProperty("card").GetInt32();
                    var item = result.Cards.GetValueOrDefault(cardId);
                    return new
                    {
                        priority = index + 1, card = cardId, question = Field(d, "question"), reason = Field(d, "reason"),
                        conflicts = Field(d, "conflicts"), limits = Field(d, "limits"), revisit = Field(d, "revisit"),
                        fresh = Field(d, "fresh"), source = new { run.MarketDigest, run.NewsDigest, run.TechnicalDigest,
                            observation = item?.Pairs.FirstOrDefault()?.Id },
                    };
                }),
            }, ResearchProtocol.Json);
            var final = saved with { Verdict = verdict, Submission = submission, State = "accepted" };
            if (await store.Change(run, run with { Statistics = final, Action = "Вывод координатора принят", Done = null, Total = null }, token) == null)
            {
                return (null, "version");
            }
            log.Write(Operation.StatisticsAccepted, run);
            return ("accepted", null);
        }
        var tests = HypothesisCatalog.Enumerate(run.Conditions.Symbol, result.Settings).ToArray();
        var ordered = Enumerable.Range(0, tests.Length).OrderBy(i => result.Cards.GetValueOrDefault(i)?.Outcome ?? 3)
            .ThenByDescending(i => result.Cards.GetValueOrDefault(i)?.Matched ?? 0);
        return (JsonSerializer.Serialize(new
        {
            manifest, accepted = saved.Verdict != null, saved.Id, saved.Attempt, result.Run, result.Revision, result.Protocol, result.Mode,
            result.Counts, result.Count, result.M, result.Limits, run.Explorations, offset,
            run.MarketDigest, run.NewsDigest, run.TechnicalDigest,
            rows = ordered.Skip(offset).Take(20).Select(id =>
            {
                var item = result.Cards.GetValueOrDefault(id);
                return new { id, test = tests[id], outcome = item?.Outcome ?? 3, reasons = item?.Reasons ?? ["Нет стартов"],
                    execution = item?.Execution ?? "Не запускалась", coverage = item?.Coverage, baseline = item?.BaseLoss, alternative = item?.VariantLoss,
                    gain = item?.Gain, intervals = item?.Intervals, matched = item?.Matched, total = item?.Total, example = item?.Pairs.FirstOrDefault() };
            }),
        }, ResearchProtocol.Json), null);
    }

    private static string RetryMessage(StatisticalReview state) => JsonSerializer.Serialize(new
    {
        state.Id, state.Attempt, retry = true, state.Failure,
    }, ResearchProtocol.Json);

    internal static StatisticalReview? Begin(Research run, JsonElement args)
    {
        var old = run.Statistics;
        if (old == null)
        {
            return args.TryGetProperty("key", out _) || args.TryGetProperty("attempt", out _) || args.TryGetProperty("id", out _)
                ? null : new(ResearchProtocol.Hash(run.Id + run.TechnicalDigest), 1, run.Generation, "initial", "running") { Keys = ["initial"] };
        }
        if (old.State == "running" && run.Generation > old.Generation)
        {
            return old with { Generation = run.Generation };
        }
        if (old.State != "retry" || old.Attempt >= 3 || Field(args, "key") is not { } key || old.Keys.Contains(key) ||
            Field(args, "id") != old.Id || !args.TryGetProperty("attempt", out var attempt) ||
            attempt.ValueKind != JsonValueKind.Number || !attempt.TryGetInt32(out var n) || n != old.Attempt)
        {
            return null;
        }
        return new(old.Id, n + 1, run.Generation, key, "running") { Keys = [.. old.Keys, key] };
    }
}
