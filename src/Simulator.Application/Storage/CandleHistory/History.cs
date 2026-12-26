using System.Security.Cryptography;
using System.Text.Json;
using Simulator.Application.Storage.Database;
using Simulator.Application.Storage.Entities;
using Simulator.Application.Storage.Repositories;

namespace Simulator.Application.Storage.CandleHistory;

using Research = Simulator.Contracts.Studies.Research;

internal sealed partial class History(ResearchStore store, ICandleCache? cache = null) : IHistoryReader
{
    public async Task Import(IEnumerable<string> lines, CancellationToken token = default)
    {
        foreach (var batch in lines.Chunk(250))
        {
            await ImportAsync(batch, token);
        }
    }

    public async Task ImportAsync(IReadOnlyList<string> portion, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var bars = portion.Select(line => JsonSerializer.Deserialize<Minute>(line, ResearchStore.Json)
            ?? throw new InvalidDataException()).ToArray();
        await using var db = store.Open();
        await using var tx = await db.Database.BeginTransactionAsync(token);
        await db.LockJournal(ResearchDb.MarketJournalLock, token);
        var ids = new Dictionary<string, long>();
        foreach (var symbol in bars.Select(b => b.Symbol).Distinct())
        {
            ids[symbol] = (await InstrumentStore.GetOrCreateAsync(db, symbol, token)).Id;
        }

        foreach (var bar in bars)
        {
            db.Add(Row(ids[bar.Symbol], bar, 1));
        }

        await db.SaveChangesAsync(token);
        await tx.CommitAsync(token);
        foreach (var bar in bars.DistinctBy(x => (x.Symbol, x.Opened / BlockKey.Width(1))))
        {
            cache?.Invalidate(bar.Symbol, 1, bar.Opened);
        }
    }

    private static CandleRow Row(long instrument, Minute bar, int minutes) => new()
    {
        InstrumentId = instrument, Minutes = minutes, OpenedAt = bar.Opened, ClosedAt = bar.Closed,
        AvailableAt = bar.Available, Open = bar.Open ?? throw new InvalidDataException(),
        High = bar.High ?? throw new InvalidDataException(), Low = bar.Low ?? throw new InvalidDataException(),
        Close = bar.Close ?? throw new InvalidDataException(), Volume = bar.Volume, Source = bar.Source,
    };

    public async Task<Research> Prepare(Research run, CancellationToken token)
    {
        var revision = await Revision(token);
        var start = run.Conditions.Start.ToUnixTimeMilliseconds();
        var end = run.Conditions.End.ToUnixTimeMilliseconds();
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var gaps = new List<string>();
        foreach (var symbol in run.Instruments())
        {
            long? previous = null;
            var expected = start;
            var earlierGap = false;
            await foreach (var bar in Versions(symbol, long.MinValue, end, revision, token, digest))
            {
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
