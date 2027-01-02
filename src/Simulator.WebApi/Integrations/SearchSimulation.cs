using System.Text.Json;
using System.Text.Json.Serialization;
using Simulator.Core.Replay;
using static Simulator.Application.Studies.StrategySearch;

namespace Simulator.WebApi.Integrations;

internal sealed class SearchSimulation(SearchSettings settings, StructureOptions structure)
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
        RespectRequiredConstructorParameters = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    private static readonly JsonSerializerOptions EvidenceJson = new(JsonSerializerDefaults.Web)
    {
        RespectRequiredConstructorParameters = true,
    };

    private sealed record Source(Scenario Scenario, string Version, HistoricalReplayManifest Manifest);

    private async Task<Source> Read(Conditions form, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(settings.EvidenceDirectory))
        {
            throw new FileNotFoundException("Не задан источник исторических данных.");
        }
        var path = Path.Combine(settings.EvidenceDirectory, form.Symbol, form.Side);
        var bytes = await File.ReadAllBytesAsync(Path.Combine(path, "scenario.json"), token);
        var scenario = JsonSerializer.Deserialize<Scenario>(bytes, EvidenceJson);
        var file = Path.Combine(path, "manifest.json");
        var manifestBytes = await File.ReadAllBytesAsync(file, token);
        var manifest = new HistoricalReplayManifest(file, manifestBytes);
        if (scenario == null || !scenario.Covers(form) || manifest.Symbol != form.Symbol ||
            manifest.Start > form.Start.ToUnixTimeMilliseconds() || manifest.End < form.End.ToUnixTimeMilliseconds())
        {
            throw new InvalidDataException("Профиль не покрывает условия исследования.");
        }
        return new(scenario, Digest(new { scenario, manifestBytes }), manifest);
    }

    internal async Task<string> Revision(Conditions form, CancellationToken token) => (await Read(form, token)).Version;

    private async Task<Source> Pinned(Research run, CancellationToken token)
    {
        var source = await Read(run.Conditions, token);
        if (source.Version != SearchBoard.Read(run.SearchState!).Evidence)
        {
            throw new InvalidDataException("Расчётное основание изменилось.");
        }
        return source;
    }

    internal sealed record CheckResult(bool Pending = false, string? Reason = null);

    internal async Task<CheckResult> Check(Research run, StrategyJob job, Assignment assignment, StrategyTrial candidate,
        ScopedOperation<IStrategyRegistry> registry, CancellationToken token)
    {
        var form = run.Conditions;
        var source = await Pinned(run, token);
        var profile = source.Scenario;
        StrategyTrial trial;
        var catalog = SearchBoard.Read(run.SearchState!).LocalRules ?? throw new InvalidDataException();
        (string Parameter, decimal Value, StrategyTrial Variant)[] neighbours;
        string? probe = null;
        try
        {
            trial = candidate.Normalize(form, profile);
            catalog.Validate(trial);
            neighbours = trial.Neighbours().ToArray();
            foreach (var neighbour in neighbours)
            {
                probe = neighbour.Parameter;
                catalog.Validate(neighbour.Variant);
            }
        }
        catch (Exception e) when (e is ArgumentException or InvalidDataException or NotSupportedException)
        {
            // Только диагностика локального нормализатора и ValidateOptions, без данных запроса.
            var reason = e switch
            {
                ArgumentOutOfRangeException => "Неизвестный масштаб структуры. Допустимы M15, H1, H4 и D1.",
                ArgumentException { ParamName: "Name" } => "Не задано название стратегии.",
                ArgumentException { ParamName: "grid" } => "Проверьте смещения, веса и параметры исполнения сетки.",
                ArgumentException { ParamName: "options" } => e.Message.Split(" (", StringSplitOptions.None)[0],
                NotSupportedException or InvalidDataException => e.Message,
                _ => "Недопустимые настройки исполнения стратегии.",
            };
            return new(Reason: probe == null ? reason : $"Соседний вариант ({probe}). {reason}");
        }
        var configuration = JsonSerializer.Serialize(trial, Json);
        var rules = JsonSerializer.Serialize(new { trial.Options, trial.Signals }, Json);
        var step = new StrategyStep("replay", [rules, trial.Scale], new()
        {
            ["window"] = trial.Window, ["filter"] = trial.Filter ? 1 : 0, ["period"] = trial.Period,
            ["multiplier"] = trial.Multiplier, ["trend"] = trial.Trend,
        });
        var idea = new StrategyIdea(trial.Name, assignment.Proposal.Idea, [step], trial.ParentId, trial.Change);
        var terms = new CalculationTerms("1m", source.Version, "full-candle:" + Number(trial.Step),
            CalculationTerms.ResearchEngine, profile.Taker * 100, profile.Slippage * 100);
        var reservation = await registry.Run(s => s.ReservePendingAsync(job, new(idea, terms), token));
        if (reservation.Lease is not { } lease)
        {
            return new(reservation.OwnPending);
        }

        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        var renewal = Renew(registry, job, lease.AttemptId, lifetime);
        try
        {
            var replay = new TrialReplay(source.Manifest.Load().Data, profile, structure);
            if (lease.NeedsBuild && !await registry.Run(s => s.BuiltAsync(job, lease.AttemptId, token)))
            {
                throw new InvalidOperationException("Резерв истёк.");
            }
            var value = replay.Run(form, trial, lifetime.Token);
            var probes = neighbours.Select(n => new Neighbour(n.Parameter, n.Value,
                replay.Run(form, n.Variant, lifetime.Token).Monthly)).ToArray();
            var card = new SearchResult(assignment.Id, lease.AttemptId, lease.VersionId, trial.Name, configuration,
                value.Net, value.Monthly, value.Mpu, value.Fees, value.Funding, profile.Slippage * 100, value.Trades,
                value.Risk.Check(form), probes)
            {
                RulesVersion = catalog.Version, Risk = value.Risk, Evidence = source.Version, EquityDrawdown = value.EquityDrawdown,
                OpenQuantity = value.OpenQuantity, Floating = value.Floating,
            };
            var failure = card.Failure(form);
            var decision = new StrategyDecision(failure ?? "Прошла проверку",
                new(value.Monthly, value.Mpu, value.Trades), Rejected: failure != null)
            {
                Report = JsonSerializer.Serialize(card),
            };
            if (!await registry.Run(s => s.FinishAsync(job, lease.AttemptId, decision, lifetime.Token)))
            {
                throw new InvalidOperationException("Не удалось подтвердить результат.");
            }
            return new();
        }
        catch
        {
            await registry.Run(s => s.FinishAsync(job, lease.AttemptId,
                new("Проверка прервана", Cancelled: token.IsCancellationRequested), CancellationToken.None));
            throw;
        }
        finally
        {
            await lifetime.CancelAsync();
            await renewal;
        }
    }

    private static async Task Renew(ScopedOperation<IStrategyRegistry> registry, StrategyJob job,
        Guid attempt, CancellationTokenSource lifetime)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        try
        {
            while (await timer.WaitForNextTickAsync(lifetime.Token))
            {
                if (!await registry.Run(s => s.RenewAsync(job, attempt, lifetime.Token)))
                {
                    await lifetime.CancelAsync();
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
        {
            // Основная операция завершена.
        }
    }

    internal static IEnumerable<(DateTimeOffset Start, DateTimeOffset End)> Seasons(Conditions form, DateTimeOffset first)
    {
        for (var year = 1; year <= form.Start.Year - first.Year; year++)
        {
            var end = form.End.AddYears(-year);
            if (end <= form.Start)
            {
                yield return (form.Start.AddYears(-year), end);
            }
        }
    }

    internal async Task<HistoryCheck[]> History(Research run, RankedResult[] finalists, CancellationToken token)
    {
        if (finalists.Length == 0)
        {
            return [];
        }
        var form = run.Conditions;
        var source = await Pinned(run, token);
        var first = DateTimeOffset.FromUnixTimeMilliseconds(source.Manifest.Start).ToOffset(form.Start.Offset);
        var replay = new TrialReplay(source.Manifest.Load().Data, source.Scenario, structure);
        return finalists.Select(row =>
        {
            var trial = JsonSerializer.Deserialize<StrategyTrial>(row.Result.Configuration, Json)!;
            PeriodResult Evaluate(DateTimeOffset start, DateTimeOffset end, out PeriodResult[] months)
            {
                months = [];
                if (start < first || start >= end || end > form.Start || row.Result.Evidence != source.Version)
                {
                    return new(start, end, null, "Нет полного покрытия той же версии истории");
                }
                try
                {
                    var value = replay.Run(form with { Start = start, End = end }, trial, token);
                    months = value.Months;
                    return new(start, end, value.Net, Monthly: value.Monthly, Loss: value.Mpu, Trades: value.Trades);
                }
                catch (InvalidDataException)
                {
                    return new(start, end, null, "Недостаточно данных для расчёта");
                }
            }

            var all = Evaluate(first, form.Start, out var months);
            var seasons = Seasons(form, first).Select(s => Evaluate(s.Start, s.End, out _));
            return new HistoryCheck(row.Result.Attempt, all, months, [.. seasons]);
        }).ToArray();
    }
}
