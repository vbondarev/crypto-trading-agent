using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Simulator.Application.Storage;
using Simulator.Contracts.Studies;

namespace Simulator.Postgres.Tests;

internal static class LandingFixture
{
    private const string Owner = "fixture:ci";

    internal static async Task PrepareAsync(string mode, CancellationToken token)
    {
        var project = Environment.GetEnvironmentVariable("COMPOSE_PROJECT_NAME");
        if (Environment.GetEnvironmentVariable("CODEX_SIMULATION") != "1" ||
            !IsTestProject(project) || mode is not ("history" or "archive" or "incompatible" or "obsolete"))
        {
            throw new InvalidOperationException("Ожидается изолированный тестовый проект.");
        }

        await using var input = Console.OpenStandardInput();
        using var payload = await JsonDocument.ParseAsync(input, cancellationToken: token);
        var rows = payload.RootElement;
        if (rows.GetArrayLength() != (mode == "archive" ? 4 : 0))
        {
            throw new InvalidDataException();
        }

        // Адрес, база и роли берутся из проверенного образа web. Секрет монтируется отдельно.
        await using var settings = File.OpenRead("/app/appsettings.json");
        using var config = await JsonDocument.ParseAsync(settings, cancellationToken: token);
        var pg = config.RootElement.GetProperty("Postgres");
        using var projection = JsonDocument.Parse(await File.ReadAllTextAsync("/run/secrets/owner", token));
        var role = projection.RootElement;
        var connection = new NpgsqlConnectionStringBuilder
        {
            Host = pg.GetProperty("Host").GetString(),
            Port = pg.GetProperty("Port").GetInt32(),
            Database = pg.GetProperty("Database").GetString(),
            Username = role.GetProperty("Username").GetString(),
            Pooling = false,
        };
        if (connection.Host != "db" || connection.Port != 5432 || connection.Database != "research" ||
            connection.Username != "research_owner")
        {
            throw new InvalidDataException();
        }

        connection["Password"] = role.GetProperty("Password").GetString();
        await using var db = new ResearchDb(connection.ConnectionString);
        await ApplyAsync(db, mode, rows, token);
    }

    internal static bool IsTestProject(string? project) =>
        project is "research-ci" or "research195tests" or "research207tests" ||
        (project != null && project.StartsWith("pair-", StringComparison.Ordinal) &&
            Guid.TryParseExact(project.AsSpan(5), "D", out _));

    internal static async Task ApplyAsync(ResearchDb db, string mode, JsonElement rows, CancellationToken token)
    {
        await using var tx = await db.Database.BeginTransactionAsync(token);
        await db.LockJournal(-1, token);
        switch (mode)
        {
            case "history":
                await HistoryAsync(db, token);
                break;
            case "archive":
                await ArchiveAsync(db, rows, token);
                // Перед проверкой двух аккаунтов подготовить общее публичное сообщение в первом минутном окне.
                var time = new DateTimeOffset(2023, 12, 31, 21, 0, 1, TimeSpan.Zero).ToUnixTimeMilliseconds();
                var item = new Simulator.Application.Studies.Publication("Fed", "https://www.federalreserve.gov/newsevents/pressreleases/test",
                    "Synthetic release", "test", "Fed", time);
                var json = JsonSerializer.Serialize(item, ResearchStore.Json);
                var key = ResearchStore.Hash(json);
                if (!await db.Set<PublicationRow>().AnyAsync(x => x.Id == key, token))
                {
                    db.Add(new PublicationRow { Id = key, Body = json });
                    db.Add(new PublicationObservationRow { PublicationId = key, Observed = time });
                    await db.SaveChangesAsync(token);
                }
                await db.Database.ExecuteSqlRawAsync("""
                    UPDATE news_channels SET enabled=true,automatic=true,verification='verified',
                        proof='Synthetic release',checked_at=now() WHERE id='Fed' AND proof IS DISTINCT FROM 'Synthetic release'
                    """, token);
                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO news_evidence(revision,publication_id,observed,available,phase_at)
                    SELECT revision,{key},{time},{time},{time} FROM news_channels WHERE id='Fed' ON CONFLICT DO NOTHING
                    """, token);
                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO news_facts(revision,id,publication_id,phase_at,available,author,action,scope,phase)
                    SELECT revision,{key},{key},{time},{time},publisher,{item.Title},topic,{item.Phase}
                    FROM news_channels WHERE id='Fed' ON CONFLICT DO NOTHING
                    """, token);
                break;
            case "incompatible":
            case "obsolete":
                await ChangeVersionAsync(db, mode, token);
                break;
            default:
                throw new InvalidDataException();
        }

        await db.SaveChangesAsync(token);
        await tx.CommitAsync(token);
    }

    private static async Task HistoryAsync(ResearchDb db, CancellationToken token)
    {
        await db.LockJournal(-2, token);
        var bad = await db.Resolve("BADUSDT", token);
        var early = await db.Resolve("EARLYUSDT", token);
        var candle = new CandleRow
        {
            InstrumentId = bad.Id, OpenedAt = 1704056400000, ClosedAt = 1704056460000,
            AvailableAt = 1704056460001, Open = 1, High = 2, Low = 1, Close = 2,
            Volume = -1, Source = ResearchContract.Source,
        };
        db.Add(candle);
        try
        {
            await db.SaveChangesAsync(token);
            throw new InvalidDataException("Отрицательный объём принят.");
        }
        catch (DbUpdateException error) when (error.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.CheckViolation, ConstraintName: "valid_candle" })
        {
            // EF вернул транзакцию к точке сохранения. Убираем только отклонённую вставку.
            db.Entry(candle).State = EntityState.Detached;
        }

        candle.InstrumentId = early.Id;
        candle.Volume = 0;
        db.Add(candle);
    }

    private static IQueryable<RunRow> Owned(ResearchDb db) =>
        db.Set<RunRow>().Where(r => db.Set<AccountRow>().Any(a => a.Id == r.AccountId && a.CodexOwnerKey == Owner));

    private static async Task ChangeVersionAsync(ResearchDb db, string mode, CancellationToken token)
    {
        var run = await Owned(db).SingleAsync(r => r.Active, token);
        var change = await db.Set<ChangeRow>().SingleAsync(c => c.RunId == run.Id && c.Version == run.Version, token);
        var state = JsonSerializer.Deserialize<Research>(change.State, ResearchStore.Json)!;
        if (mode == "incompatible")
        {
            run.ApiVersion = "unsupported";
        }
        else
        {
            run.InstructionVersion = new string('0', 64);
        }

        change.State = JsonSerializer.Serialize(state with
        {
            ApiVersion = run.ApiVersion, InstructionVersion = run.InstructionVersion,
        }, ResearchStore.Json);
    }

    private static async Task ArchiveAsync(ResearchDb db, JsonElement rows, CancellationToken token)
    {
        var template = await Owned(db).OrderByDescending(r => r.RunNo).FirstAsync(token);
        var version = await db.Set<ChangeRow>().MaxAsync(c => c.Version, token);
        foreach (var item in rows.EnumerateArray())
        {
            var errors = new Dictionary<string, string[]>();
            var form = Conditions.Parse(item.GetProperty("conditions"), errors);
            var status = item.GetProperty("state").Deserialize<ResearchStatus>(ResearchStore.Json);
            if (errors.Count != 0 || status is not (ResearchStatus.Error or ResearchStatus.Completed))
            {
                throw new InvalidDataException();
            }

            var id = Guid.ParseExact(item.GetProperty("id").GetString()!, "N");
            var instrument = await db.Resolve(form.Symbol, token);
            var run = new Research(id.ToString("N"), form, template.InstructionVersion, checked(++version))
            {
                ApiVersion = template.ApiVersion, MethodologyVersion = template.MethodologyVersion,
                Generation = template.Generation, Sequence = template.SequenceNo, ContextRead = template.ContextRead,
                Results = item.GetProperty("results").Deserialize<string[]>()!, State = status, Active = false,
                Probe = false, Finished = item.GetProperty("finished").GetDateTimeOffset(),
                Reason = item.GetProperty("reason").GetString(),
            };
            db.Add(new RunRow
            {
                Id = id, ProfileId = template.ProfileId, AccountId = template.AccountId, InstrumentId = instrument.Id,
                Version = version, RequestKey = $"fixture-{version}", Fingerprint = ResearchStore.Hash(item.GetRawText()),
                Status = status.ToString(), InstructionVersion = run.InstructionVersion, ApiVersion = run.ApiVersion,
                MethodologyVersion = run.MethodologyVersion, Results = JsonSerializer.Serialize(run.Results),
                ContextRead = run.ContextRead, Generation = run.Generation, SequenceNo = run.Sequence, Stage = run.Stage,
                CreatedAt = template.CreatedAt, FinishedAt = run.Finished.Value.UtcDateTime, Reason = run.Reason,
            });
            db.Add(new ParametersRow
            {
                RunId = id, Side = form.Side, StartAt = form.Start.UtcDateTime, EndAt = form.End.UtcDateTime,
                Deposit = form.Deposit, Capital = form.Capital, Leverage = form.Leverage, Reinvest = form.Reinvest,
                Gain = form.Gain, Loss = form.Loss, Sensitivity = form.Sensitivity,
            });
            db.Add(new ChangeRow
            {
                Version = version, RunId = id, RecordedAt = DateTime.UtcNow,
                State = JsonSerializer.Serialize(run, ResearchStore.Json),
            });
            // Порядок выдачи архива определяется номером запуска.
            await db.SaveChangesAsync(token);
        }
    }
}
