using System.Text.Json;

namespace Simulator.WebApi.Integrations;

internal sealed partial class MarketMcp
{
    private async Task<string?> Events(Research run, string tool, JsonElement args, CancellationToken token)
    {
        if (run.Sequence != 2 || run.MarketDigest == null || run.ApiVersion != ResearchContract.ApiVersion ||
            args.ValueKind != JsonValueKind.Object)
        {
            return null;
        }
        var row = await store.News(run.Id, token);
        if (tool == "events")
        {
            if (args.EnumerateObject().Count() != 1 || !args.TryGetProperty("sources", out var list) ||
                list.ValueKind != JsonValueKind.Array || list.GetArrayLength() is < 1 or > 6)
            {
                return null;
            }
            var channels = list.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? x.GetString()! : "")
                .Distinct().Order(StringComparer.Ordinal).ToArray();
            var key = string.Join(",", channels);
            if (channels.Except(NewsSource.Channels).Any() || channels.Length != list.GetArrayLength())
            {
                return null;
            }

            if (row == null)
            {
                log.Write(Operation.NewsStarted, run);
                try
                {
                    row = await Collect(run, channels, key, token);
                }
                catch (OperationCanceledException)
                {
                    log.Write(Operation.NewsCancelled, run);
                    throw;
                }
                catch
                {
                    log.Write(Operation.NewsFailed, run);
                    throw;
                }
            }
            if (row == null || await store.Read(run.Id, token) is not { Active: true, Cancelling: false } current ||
                current.Session != run.Session || current.Generation != run.Generation)
            {
                return null;
            }
            log.Write(Operation.NewsPinned, run);
            return Model(row);
        }

        if (row == null || args.EnumerateObject().Count() != 2 || !args.TryGetProperty("digest", out var digest) ||
            !args.TryGetProperty("conclusion", out var conclusion) || conclusion.ValueKind != JsonValueKind.String)
        {
            return null;
        }
        var report = ReadReport(row);
        var fingerprint = Fingerprint(report);
        var choice = conclusion.GetString()!;
        if (digest.ToString() != fingerprint || !Explanations(report).TryGetValue(choice, out var assessment))
        {
            return null;
        }
        if (run.NewsDigest != null)
        {
            return run.NewsDigest == fingerprint && run.NewsConclusion == assessment ? "accepted" : null;
        }
        if (await store.Change(run, run with { NewsDigest = fingerprint, NewsConclusion = assessment,
            Action = "События проверены", Stage = 1 }, token) == null)
        {
            return null;
        }
        log.Write(Operation.NewsAccepted, run);
        return "accepted";
    }

    private static NewsAnalysis.Report ReadReport(NewsRow row) => ResearchStore.Hash(row.Report) == row.Digest
        ? JsonSerializer.Deserialize<NewsAnalysis.Report>(row.Report, ResearchStore.Json)! : throw new InvalidDataException();

    private static Dictionary<string, string> Explanations(NewsAnalysis.Report report)
    {
        var choices = new Dictionary<string, string>();
        if (report.Events.Length == 0)
        {
            choices.Add("insufficient", "Нет подтверждённых редакций в периоде. Судить об отсутствии событий нельзя.");
            choices.Add("coverage", "Архив не позволяет сопоставить новости с движением цены в этом периоде.");
            return choices;
        }
        if (report.Events.Any(e => e.Mixed))
        {
            choices.Add("overlap", "Окна пересекаются. Разделить реакцию на отдельные сообщения нельзя.");
        }
        if (report.Events.Any(e => e.Reaction.Controls == 0))
        {
            choices.Add("baseline", "Для части событий нет сопоставимых периодов. Обычность реакции не установлена.");
        }
        if (report.Events.Any(e => e.Reaction.After == null))
        {
            choices.Add("incomplete", "Не все окна после сообщения полны. Оценка ограничена доступными часами.");
        }
        choices.Add("descriptive", "Движение цены и объёма сопоставлено по времени. Причина движения не установлена.");
        return choices;
    }

    // Журнал текущей загрузки виден владельцу, но не участвует даже косвенно в срезе модели.
    internal static string Fingerprint(NewsAnalysis.Report report) =>
        ResearchStore.Hash(JsonSerializer.Serialize(report with { Acquisition = null }, ResearchStore.Json));

    internal static string Model(NewsRow row)
    {
        var report = ReadReport(row);
        return JsonSerializer.Serialize(new
        {
            sources = row.Sources.Split(','), digest = Fingerprint(report), count = report.Events.Length, controls = report.Events.Sum(e => e.Reaction.Controls),
            report.Summary, coverage = report.Coverage.Select(x => new { x.Source, x.Status, x.From, x.Until }),
            choices = Explanations(report),
            observations = report.Events.Take(20).Select(x => new { x.Fact.Time, x.Mixed, x.Reaction.After }),
        }, ResearchStore.Json);
    }

    private async Task<NewsRow?> Collect(Research run, string[] channels, string key, CancellationToken token)
    {
        var start = run.Conditions.Start.ToUnixTimeMilliseconds();
        var end = run.Conditions.End.ToUnixTimeMilliseconds();
        var directory = channels.Contains("Project") ? await store.Sources(run.Conditions.Symbol, token) : [];
        var batches = await Task.WhenAll(channels.Select(channel => news.Collect(channel, directory, start, store, token)));
        var revisions = (await store.Revisions(end, token)).Where(x => x.Item.Source != "Project" ||
            directory.Any(d => d.Asset == x.Item.Identity && NewsTransport.Trusted(d) &&
                (d.Url == x.Item.Url || (d.Format == "rss" && new Uri(x.Item.Url).Host == d.Host)))).ToArray();
        var facts = NewsAnalysis.Select(revisions, channels, run.Conditions.Symbol, start, end);
        var acquisition = batches.Select(x => x.Coverage).Concat(NewsSource.Channels.Except(channels)
            .Select(x => new Publication.Coverage(x, "Не запрошен"))).ToArray();
        var inputs = facts.Length == 0 ? [] : await source.Inputs(run, token);
        var coverage = NewsAnalysis.Coverage(await store.CoverageTimes(end, run.Conditions.Symbol, token), channels, start, end);
        var report = NewsAnalysis.Calculate(facts, coverage, inputs, start, end, token);
        // Полный текст остаётся в неизменяемом архиве. Отчёт содержит только проверяемые реквизиты.
        report = report with
        {
            Acquisition = acquisition,
            Events = report.Events.Select(e => e with
            {
                Fact = e.Fact with
                {
                    Versions = e.Fact.Versions.Select(v => v with { Item = v.Item with { Text = "" } }).ToArray(),
                },
            }).ToArray(),
        };
        var versions = facts.Select(x => JsonSerializer.Serialize(new { x.Key, x.Time, ids = x.Versions.Select(v => v.Id) },
            ResearchStore.Json)).ToArray();
        return await store.PinNews(run, key, batches.SelectMany(x => x.ids).ToArray(), versions, directory,
            JsonSerializer.Serialize(report, ResearchStore.Json), token);
    }
}
