using System.Text.Json;

namespace Simulator.WebApi.Integrations;

internal sealed partial class MarketMcp
{
    internal async Task<NewsSelection> SelectionAsync(Research run, CancellationToken token) =>
        (await store.SelectNewsAsync(run.Conditions.Symbol, token, Guid.Parse(run.Id))).Limit(news.SourceLimit);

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
            if (args.EnumerateObject().Count() != 2 || !args.TryGetProperty("sources", out var list) ||
                !args.TryGetProperty("selection", out var version) || version.ValueKind != JsonValueKind.String ||
                list.ValueKind != JsonValueKind.Array || list.GetArrayLength() > 1000)
            {
                return null;
            }
            var channels = list.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? x.GetString()! : "")
                .Distinct().Order(StringComparer.Ordinal).ToArray();
            var key = string.Join(",", channels);
            if (channels.Length != list.GetArrayLength() || channels.Any(x => x.Length == 0 || x.Contains(',')) ||
                (row != null && (row.Sources != key || PinnedSelection(row) != version.GetString())))
            {
                return null;
            }

            if (row == null)
            {
                log.Write(Operation.NewsStarted, run);
                try
                {
                    var saved = await store.RequestAsync(run.Id, token);
                    var selection = saved?.Selection ?? await SelectionAsync(run, token);
                    if (version.GetString() != selection.Key(run.Id, run.MarketDigest) ||
                        !channels.SequenceEqual(selection.Channels.Select(x => x.Id).Order(StringComparer.Ordinal)))
                    {
                        return null;
                    }
                    var proposed = saved ?? new NewsSelection.Request(selection, news.Settings,
                        Math.Max(0, run.Conditions.Start.ToUnixTimeMilliseconds() - news.Context),
                        run.Conditions.End.ToUnixTimeMilliseconds());
                    row = await store.WithRequestAsync(run, proposed,
                        request => Collect(run, request, channels, key, token), token);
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
            if (row == null || row.Sources != key || PinnedSelection(row) != version.GetString() ||
                await store.Read(run.Id, token) is not { Active: true, Cancelling: false } current ||
                current.Session != run.Session || current.Generation != run.Generation)
            {
                return null;
            }
            log.Write(Operation.NewsPinned, run);
            return Model(row, news.ModelLimit);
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

    internal static string PinnedSelection(NewsRow row) => ReadReport(row).SelectionKey ?? row.Digest;

    internal static NewsAnalysis.Report ReadReport(NewsRow row) => ResearchStore.Hash(row.Report) == row.Digest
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
        ResearchStore.Hash(JsonSerializer.Serialize(report with { Acquisition = null, SelectionKey = null }, ResearchStore.Json));

    internal static string Model(NewsRow row, int modelLimit)
    {
        var report = ReadReport(row);
        return JsonSerializer.Serialize(new
        {
            sources = row.Sources.Split(',', StringSplitOptions.RemoveEmptyEntries), digest = Fingerprint(report), count = report.Events.Length, controls = report.Events.Sum(e => e.Reaction.Controls),
            report.Summary, report.Roles, coverage = report.Coverage.Select(x => new { x.Source, x.Status, x.From, x.Until }),
            choices = Explanations(report),
            observations = report.Events.Take(report.ModelLimit ?? modelLimit).Select(x => new
            {
                x.Fact.Time, x.Mixed, x.Reaction.After,
                phases = x.Fact.Phases.Select(p => Statement(x.Fact, p, report.Roles)),
            }),
        }, ResearchStore.Json);
    }

    private static object Statement(NewsAnalysis.Fact fact, NewsAnalysis.PhaseWindow phase, NewsAnalysis.SourceRole[]? roles)
    {
        var proof = phase.Confirmation;
        var version = fact.Versions.FirstOrDefault(v => v.Id == proof?.Evidence)
            ?? fact.Versions.FirstOrDefault(v => phase.Phase == "Реализация · ретроспективно"
                ? v.Item.Occurred == phase.Time && v.Item.Phase == "Факт"
                : v.Available == phase.Time && v.Item.Phase == phase.Phase);
        var item = version?.Item;
        var role = roles?.FirstOrDefault(r => r.Id == item?.Source);
        var parts = item?.Topic?.Split('/');
        var listing = parts is ["BYBIT" or "OKX", _, "PERPETUAL CONTRACT" or "SPOT", "list" or "delist", _]
            && parts[1].Length is > 0 and <= 64 && parts[1].All(char.IsAsciiLetterOrDigit);
        return new
        {
            assertion = ResearchStore.Hash(JsonSerializer.Serialize(new { fact.Key, phase.Phase, phase.Time, version?.Id })),
            phase.Phase, phase.Time, source = item?.Source, version = version?.Id,
            role = role?.Purpose, scope = role?.Category, subject = listing ? parts![0] : role?.Publisher,
            action = listing ? parts![3] : proof?.Evidence != null ? "publication" : "unclassified",
            target = listing ? parts![1] : version?.Id, market = listing ? parts![2] : null,
            available = version?.Available, observed = version?.Observed, basis = "archive-observation",
            confirmed = proof?.Evidence != null, reason = proof?.Reason, evidence = proof?.Evidence,
        };
    }

    private async Task<NewsRow?> Collect(Research run, NewsSelection.Request request, string[] channels, string key, CancellationToken token)
    {
        var start = run.Conditions.Start.ToUnixTimeMilliseconds();
        var end = run.Conditions.End.ToUnixTimeMilliseconds();
        var selection = request.Selection;
        var from = request.From;
        var loader = news.Restore(request.Options);
        async Task<NewsSelection> Admitted()
        {
            var active = await store.SelectNewsAsync(run.Conditions.Symbol, token, Guid.Parse(run.Id));
            return active with
            {
                Channels = [.. active.Channels.Where(x => selection.Channels.Any(y =>
                    (x with { Epoch = y.Epoch }) == y && selection.Storage == active.Storage))],
            };
        }
        var before = await Admitted();
        var fetched = await loader.AcquireAsync(before, from, end, token);
        var current = await Admitted();
        var revoked = channels.Except(current.Channels.Select(x => x.Id)).ToHashSet();
        var acquisition = fetched.Where(x => !revoked.Contains(x.Source))
            .Concat(revoked.Select(id => new Publication.Coverage(id, "Допуск отозван или канал изменён, пробел"))).ToArray();
        var revisions = new List<Publication.Revision>();
        var scans = new Dictionary<string, long[]>();
        var claims = new List<NewsDay.Claim>();
        foreach (var channel in current.Channels)
        {
            if (channel.Trial)
            {
                scans[channel.Id] = [];
                continue;
            }
            var data = await news.ReadAsync(current, channel, from, end, token);
            if (data == null)
            {
                return null;
            }
            claims.AddRange(data.Facts);
            revisions.AddRange(data.Versions.Select(v => channel.Asset == null ? v :
                v with { Item = v.Item with { Asset = run.Conditions.Symbol, Identity = channel.Asset } }));
            scans[channel.Id] = data.Coverage.Where(x => x.Complete && x.Observed < end).Select(x => x.Observed).ToArray();
        }
        var macro = current.Channels.Where(x => x.Category == "macro").Select(x => x.Id).ToHashSet();
        var facts = NewsAnalysis.Select(revisions.ToArray(), channels, run.Conditions.Symbol, start, end, macro);
        var inputs = facts.Length == 0 ? [] : await source.Inputs(run, token);
        var coverage = NewsAnalysis.Coverage(scans, channels, start, end);
        if (!current.Channels.Any(x => x.Category == "project" && !x.Trial))
        {
            coverage = [.. coverage, new Publication.Coverage("project", "Нет подтверждённой привязки или допущенных источников проекта, пробел")];
        }
        var report = NewsAnalysis.Calculate(facts, coverage, inputs, start, end, token);
        // Полный текст остаётся в неизменяемом архиве. Отчёт содержит только проверяемые реквизиты.
        report = report with
        {
            Acquisition = acquisition,
            ModelLimit = loader.ModelLimit,
            SelectionKey = selection.Key(run.Id, run.MarketDigest!),
            Roles = selection.Channels.Select(NewsAnalysis.SourceRole.Of).ToArray(),
            SourceNames = selection.Channels.ToDictionary(x => x.Id, x => $"{x.Name} · {x.Topic}"),
            Events = report.Events.Select(e => e with
            {
                Fact = e.Fact with
                {
                    Phases = e.Fact.Phases.Select(phase => phase with
                    {
                        Confirmation = NewsProof.Check(e.Fact, phase, current.Channels, claims, run.Conditions.Symbol, end),
                    }).ToArray(),
                    Versions = e.Fact.Versions.Select(v => v with { Item = v.Item with { Text = "" } }).ToArray(),
                },
            }).ToArray(),
        };
        var versions = facts.Select(x => JsonSerializer.Serialize(new { x.Key, x.Time, ids = x.Versions.Select(v => v.Id) },
            ResearchStore.Json)).ToArray();
        return await store.PinNews(run, key, revisions.Select(x => x.Id).Distinct().ToArray(), versions, [],
            JsonSerializer.Serialize(report, ResearchStore.Json), token, current, Publication.Compare(revisions.ToArray(), end));
    }
}
