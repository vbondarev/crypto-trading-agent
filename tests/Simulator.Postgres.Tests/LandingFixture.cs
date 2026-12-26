using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Simulator.Contracts.Studies;
using Simulator.Persistence.Database;
using Simulator.Persistence.Entities;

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

        // Обвязка стенда сверяет порт с конкретным контейнером и тестовым томом.
        // Не принимаем имя сервера, произвольную строку подключения или рабочую конфигурацию.
        var path = Environment.GetEnvironmentVariable("POSTGRES_OWNER_FILE");
        if (!int.TryParse(Environment.GetEnvironmentVariable("RESEARCH_DB_PORT"), out var port) ||
            port is < 1024 or > 65535 or 5432 or 58195 ||
            string.IsNullOrEmpty(path) || !Path.IsPathFullyQualified(path))
        {
            throw new InvalidDataException();
        }
        var file = new FileInfo(path);
        if (file.Name != "OWNER" || file.LinkTarget != null || file.Directory is not { } directory ||
            directory.LinkTarget != null || !directory.Name.StartsWith("landing-test-", StringComparison.Ordinal) ||
            directory.Parent?.FullName != Path.TrimEndingDirectorySeparator(Path.GetTempPath()))
        {
            throw new InvalidDataException();
        }
        await using var inputFile = file.OpenRead();
        using var projection = await JsonDocument.ParseAsync(inputFile,
            new() { AllowDuplicateProperties = false }, token);
        var role = projection.RootElement;
        if (role.GetProperty("Username").GetString() != "research_owner" ||
            role.GetProperty("Password").GetString() is not { Length: 64 } password ||
            !password.All(char.IsAsciiHexDigit))
        {
            throw new InvalidDataException();
        }
        var connection = new NpgsqlConnectionStringBuilder
        {
            Host = "127.0.0.1", Port = port, Database = "research",
            Username = "research_owner", Password = password, Pooling = false,
        };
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
                var json = JsonSerializer.Serialize(item, ResearchProtocol.Json);
                var key = ResearchProtocol.Hash(json);
                if (!await db.PublicationVersions.AnyAsync(x => x.Id == key, token))
                {
                    db.Add(new PublicationRow { Id = key, Body = json, BodyBytes = System.Text.Encoding.UTF8.GetByteCount(json) });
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
                    INSERT INTO news_facts(revision,id,publication_id,phase_at,available,author,action,scope,phase,supersedes,withdrawn,fact_bytes)
                    SELECT v.*,octet_length(v::text) FROM (
                        SELECT revision,{key},{key},{time},{time},publisher,{item.Title},topic,{item.Phase},NULL,false
                        FROM news_channels WHERE id='Fed') v ON CONFLICT DO NOTHING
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
        var bad = await InstrumentStore.GetOrCreateAsync(db, "BADUSDT", token);
        var early = await InstrumentStore.GetOrCreateAsync(db, "EARLYUSDT", token);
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
        db.ResearchRuns.Where(r => db.Accounts.Any(a => a.Id == r.AccountId && a.CodexOwnerKey == Owner));

    private static async Task ChangeVersionAsync(ResearchDb db, string mode, CancellationToken token)
    {
        var run = await Owned(db).SingleAsync(r => r.Active, token);
        var change = await db.ResearchChanges.SingleAsync(c => c.RunId == run.Id && c.Version == run.Version, token);
        var state = JsonSerializer.Deserialize<Research>(change.State, ResearchProtocol.Json)!;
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
        }, ResearchProtocol.Json);
    }

    private static async Task ArchiveAsync(ResearchDb db, JsonElement rows, CancellationToken token)
    {
        var template = await Owned(db).OrderByDescending(r => r.RunNo).FirstAsync(token);
        var version = await db.ResearchChanges.MaxAsync(c => c.Version, token);
        foreach (var item in rows.EnumerateArray())
        {
            var errors = new Dictionary<string, string[]>();
            var form = Conditions.Parse(item.GetProperty("conditions"), errors);
            var status = item.GetProperty("state").Deserialize<ResearchStatus>(ResearchProtocol.Json);
            if (errors.Count != 0 || status is not (ResearchStatus.Error or ResearchStatus.Completed))
            {
                throw new InvalidDataException();
            }

            var id = Guid.ParseExact(item.GetProperty("id").GetString()!, "N");
            var instrument = await InstrumentStore.GetOrCreateAsync(db, form.Symbol, token);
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
                Version = version, RequestKey = $"fixture-{version}", Fingerprint = ResearchProtocol.Hash(item.GetRawText()),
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
                State = JsonSerializer.Serialize(run, ResearchProtocol.Json),
            });
            // Порядок выдачи архива определяется номером запуска.
            await db.SaveChangesAsync(token);
        }
    }
}
