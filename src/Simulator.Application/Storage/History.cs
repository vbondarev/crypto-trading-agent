using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Simulator.Application.Studies;

namespace Simulator.Application.Storage;

using Research = Simulator.Application.Studies.Research;

internal sealed partial class History(ResearchStore store) : IHistoryReader
{
    public void Import(IEnumerable<string> lines)
    {
        using var db = store.Open();
        foreach (var portion in lines.Chunk(250))
        {
            InsertBatch(db, portion);
            // Даём второму писателю SQLite возможность получить блокировку между пакетами.
            Thread.Sleep(3);
        }
    }

    public async Task ImportAsync(IReadOnlyList<string> portion, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using (var db = store.Open())
        {
            InsertBatch(db, portion);
        }

        await Task.Delay(3, token);
    }

    private static void InsertBatch(Microsoft.Data.Sqlite.SqliteConnection db, IEnumerable<string> portion)
    {
        using var tx = db.BeginTransaction();
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "INSERT INTO candles(symbol,opened,body) VALUES($symbol,$opened,$body)";
        foreach (var line in portion)
        {
            var minute = JsonSerializer.Deserialize<Minute>(line, ResearchStore.Json) ?? throw new InvalidDataException();
            cmd.Parameters.Clear();
            cmd.Parameters.AddWithValue("$symbol", minute.Symbol);
            cmd.Parameters.AddWithValue("$opened", minute.Opened);
            cmd.Parameters.AddWithValue("$body", line);
            cmd.ExecuteNonQuery();
        }

        tx.Commit();
    }

    public Research Prepare(Research run, CancellationToken token)
    {
        using var db = store.Open();
        using var tx = db.BeginTransaction(deferred: true);
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT coalesce(max(id),0) FROM candles";
        // Версии только добавляются, поэтому по этой границе можно восстановить даже заменённые строки.
        var revision = (long)cmd.ExecuteScalar()!;
        var start = run.Conditions.Start.ToUnixTimeMilliseconds();
        var end = run.Conditions.End.ToUnixTimeMilliseconds();
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var gaps = new List<string>();
        foreach (var symbol in run.Instruments())
        {
            cmd.Parameters.Clear();
            cmd.Parameters.AddWithValue("$symbol", symbol);
            cmd.Parameters.AddWithValue("$end", end);
            cmd.Parameters.AddWithValue("$revision", revision);
            // Контрольная сумма охватывает и прежние версии для исторических решений.
            cmd.CommandText = """
                SELECT body FROM candles WHERE symbol=$symbol AND opened<$end AND id<=$revision ORDER BY opened,id
                """;
            using (var versions = cmd.ExecuteReader())
            {
                while (versions.Read())
                {
                    token.ThrowIfCancellationRequested();
                    digest.AppendData(Encoding.UTF8.GetBytes(versions.GetString(0) + "\n"));
                }
            }

            cmd.CommandText = """
                SELECT body, opened FROM candles WHERE id IN
                  (SELECT max(id) FROM candles WHERE symbol=$symbol AND opened<$end AND id<=$revision GROUP BY opened)
                ORDER BY opened
                """;
            using var reader = cmd.ExecuteReader();
            long? previous = null;
            var expected = start;
            var earlierGap = false;
            while (reader.Read())
            {
                token.ThrowIfCancellationRequested();
                var raw = reader.GetString(0);
                var opened = reader.GetInt64(1);
                Minute? bar;
                try
                {
                    bar = JsonSerializer.Deserialize<Minute>(raw, ResearchStore.Json);
                }
                catch (JsonException)
                {
                    bar = null;
                }

                if (bar == null || opened != bar.Opened)
                {
                    if (opened >= start)
                    {
                        return Missing(run, symbol, opened, "повреждена запись свечи");
                    }

                    earlierGap = true;
                    continue;
                }
                var error = Check(bar, symbol, now);
                if (bar.Opened < start)
                {
                    earlierGap |= error != null || (previous.HasValue && previous + 60000 != bar.Opened);
                    previous = bar.Opened;
                    continue;
                }

                if (expected != bar.Opened || error != null)
                {
                    return Missing(run, symbol, expected, expected != bar.Opened ? "пропуск" : error!);
                }

                expected += 60000;
            }

            if (expected != end)
            {
                return Missing(run, symbol, expected, "пропуск");
            }

            if (earlierGap || previous + 60000 != start)
            {
                gaps.Add(symbol);
            }
        }

        return run with
        {
            State = ResearchStatus.Starting,
            DataVersion = $"{revision}-{Convert.ToHexString(digest.GetHashAndReset())}",
            Warning = gaps.Count == 0 ? null : "Ограничена ранняя история: " + string.Join(", ", gaps),
        };
    }

    internal static string? Check(Minute m, string symbol, long now)
    {
        if (m.Symbol != symbol || m.Source != ResearchContract.Source || m.Opened % 60000 != 0)
        {
            return "неверный инструмент, источник или интервал";
        }

        if (m.Closed != m.Opened + 60000 || m.Available < m.Closed || m.Available > now)
        {
            return "свеча не закрыта или недоступна";
        }

        if (m.Volume is null or < 0)
        {
            return "нет корректного объёма";
        }

        return m.Low is null or <= 0 || m.High is null || m.Open is null || m.Close is null ||
            m.Open < m.Low || m.Open > m.High || m.Close < m.Low || m.Close > m.High ? "некорректные цены" : null;
    }

    internal static Research Missing(Research run, string symbol, long time, string error) =>
        run.Finish(ResearchStatus.MissingData, $"{symbol} [{DateTimeOffset.FromUnixTimeMilliseconds(time):u}, +1 мин): {error}");
}
