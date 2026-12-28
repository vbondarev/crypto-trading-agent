using System.Text.Json;

namespace Simulator.WebApi.Integrations;

internal sealed partial class MarketMcp
{
    private async Task<string?> Technical(Research run, string tool, JsonElement args, CancellationToken token)
    {
        if (structure == null || run.ApiVersion != ResearchContract.ApiVersion || run.Sequence != 2 ||
            run.NewsDigest == null || run.NewsConclusion == null || run.MarketDigest == null ||
            args.ValueKind != JsonValueKind.Object)
        {
            return null;
        }
        var submit = tool == "submitTechnical";
        var fields = args.EnumerateObject().Count();
        if (submit && (fields != 2 || run.TechnicalDigest == null) ||
            !submit && fields > 0 && !args.TryGetProperty("scale", out _))
        {
            return null;
        }
        TechnicalReport report;
        if (run.TechnicalDigest == null)
        {
            if (run.Comparison is { } card &&
                (card.Configuration != structure.Fingerprint || card.Revision != run.DataVersion))
            {
                log.Write(Operation.TechnicalFailed, run);
                return null;
            }
            log.Write(Operation.TechnicalStarted, run);
            try
            {
                if (await researchNews.News(run.Id, token) is not { IsIntact: true } pinned ||
                    Fingerprint(pinned.ReadReport()) != run.NewsDigest ||
                    await store.Calculation(run.Id, token) is not { } market || ResearchProtocol.Hash(market) != run.MarketDigest)
                {
                    throw new InvalidDataException();
                }
                async Task Progress(int done)
                {
                    run = await store.Change(run, run with { Stage = 2, Done = done, Total = 2 * structure.Scales.Length + 2,
                        Action = done > 2 * structure.Scales.Length ? "Сравниваем окна и индикаторы" :
                            done == 2 * structure.Scales.Length ? "Связываем наблюдения" :
                            done >= structure.Scales.Length ? "Откаты, пробои и отскоки · " + structure.Scales[done - structure.Scales.Length] :
                            "Разметка движений · " + structure.Scales[done] },
                        token) ?? throw new OperationCanceledException();
                }
                await Progress(0);
                var inputs = new Dictionary<string, Comparisons.Input>();
                var result = await source.Structure(run, structure, Progress, token, inputs);
                var news = pinned.ReadReport();
                var episodes = await Outcomes.Analyze(result, news, structure, Progress, token);
                report = TechnicalReport.Compose(result, JsonSerializer.Deserialize<MarketAnalysis.Report>(market, ResearchProtocol.Json)!,
                    news, run.NewsConclusion!, episodes);
                await Progress(2 * structure.Scales.Length + 1);
                var utility = Comparisons.Analyze(run, result, episodes, structure, inputs, token);
                report = report with { Utility = utility, Conclusion = report.Conclusion + " " + utility.Summary };
                var body = JsonSerializer.Serialize(report, ResearchProtocol.Json);
                if (!await store.AcceptTechnical(run, body, token))
                {
                    throw new OperationCanceledException();
                }
                run = run with { TechnicalDigest = ResearchProtocol.Hash(body) };
                log.Write(Operation.TechnicalAccepted, run);
            }
            catch (OperationCanceledException)
            {
                log.Write(Operation.TechnicalCancelled, run);
                return null;
            }
            catch
            {
                log.Write(Operation.TechnicalFailed, run);
                throw;
            }
        }
        else if (await store.Technical(run.Id, run.TechnicalDigest, token) is { } saved)
        {
            report = TechnicalReport.Decode(saved);
            if (report.Episodes == null || report.Utility == null)
            {
                return null;
            }
        }
        else
        {
            return null;
        }
        if (await store.Read(run.Id, token) is not { Active: true, Cancelling: false, ContextRead: true } current ||
            current.Generation != run.Generation || current.Session != run.Session || current.TechnicalDigest != run.TechnicalDigest)
        {
            return null;
        }
        if (submit)
        {
            if (!args.TryGetProperty("digest", out var digest) || digest.ToString() != current.TechnicalDigest ||
                !args.TryGetProperty("conclusion", out var conclusion) || conclusion.ToString() != report.Conclusion)
            {
                return null;
            }
            if (current.Conclusion != null)
            {
                return current.Conclusion == report.Conclusion ? "accepted" : null;
            }
            if (await store.Change(current, current with { Conclusion = report.Conclusion, Stage = 3, Done = null, Total = null,
                Action = "Проверка рыночных гипотез" }, token) == null)
            {
                return null;
            }
            log.Write(Operation.TechnicalConclusion, current);
            return "accepted";
        }
        if (fields == 0)
        {
            return JsonSerializer.Serialize(report.Summary(current.TechnicalDigest!), ResearchProtocol.Json);
        }
        var offset = 0;
        if (report.Structure.Scales.FirstOrDefault(s => s.Name == args.GetProperty("scale").ToString()) is not { } scale ||
            args.TryGetProperty("offset", out var page) && (page.ValueKind != JsonValueKind.Number || !page.TryGetInt32(out offset) || offset < 0))
        {
            return null;
        }
        var outcomes = report.Episodes!.Scales[scale.Name];
        var study = report.Utility!;
        var scope = study.Inventory[scale.Name];
        return JsonSerializer.Serialize(new
        {
            utility = new
            {
                scope.Windows, scope.ZoneOnly,
                durations = scope.Durations.ToDictionary(p => p.Key, p => p.Value.Skip(offset).Take(20)),
                rows = study.Rows.Where(r => r.Slice.Scale == scale.Name).Skip(offset).Take(20),
                observations = study.Anchors.Where(a => a.Slice.Scale == scale.Name).Skip(offset).Take(20),
                features = scope.Features.Skip(offset).Take(20),
            },
            depths = outcomes.Depths.Skip(offset).Take(20), bounces = outcomes.Bounces.Skip(offset).Take(20),
            exits = outcomes.Exits.Skip(offset).Take(20), matrix = outcomes.Matrix.Skip(offset).Take(20),
            comparisons = outcomes.Comparisons.Skip(offset).Take(20), rates = outcomes.Rates.Skip(offset).Take(20),
            links = report.Episodes.Links.Where(l => l.Scale == scale.Name).Skip(offset).Take(20),
            scale.Name, offset, samples = scale.Samples.Skip(offset).Take(20), levels = scale.Zones.Skip(offset).Take(20),
            movements = scale.Legs.Skip(offset).Take(20).Select(l => new { leg = l, group = report.Structure.Groups[l.Id] }),
            contacts = scale.Contacts.Skip(offset).Take(20), points = scale.Points.Skip(offset).Take(20),
        }, ResearchProtocol.Json);
    }
}
