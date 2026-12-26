using System.Security.Cryptography;
using System.Text.Json;

namespace Simulator.Application.Storage.CandleHistory;

using Research = Simulator.Contracts.Studies.Research;

internal abstract partial class History : IHistoryReader, ICandleReader
{
    internal CandleMetrics Metrics { get; } = new();
    internal abstract bool Cached { get; }

    internal abstract IAsyncEnumerable<Minute> Stream(string symbol, int minutes, long from, long to, long revision,
        CancellationToken token);

    internal abstract Task SaveBars(Minute[] bars, CancellationToken token);

    internal abstract Task<long> Revision(CancellationToken token = default);

    internal abstract Task<long?> Pinned(string id, string symbol, long from, long to, CancellationToken token = default);

    internal abstract Task Pin(string id, string symbol, long from, long to, long revision, string digest, CancellationToken token, Contracts.Studies.Research expected);

    internal abstract Task<List<(long From, long To, long? Revision)>> Parts(string id, string symbol, long from, long to, CancellationToken token = default);

    internal abstract Task<string?> Page(string run, string filter, string? cursor, bool previous = false, CancellationToken token = default);

    internal abstract Task RecordPage(string run, string filter, string? cursor, string text, Research expected, CancellationToken token);

    internal abstract Task<(PageReservation? Lease, List<Minute> Bars, bool Busy)> Reserve(
        string symbol, int minutes, long from, long to, HashSet<long> attempted, CancellationToken token);

    internal abstract Task<HashSet<long>?> Publish(string symbol, PageReservation lease, List<Minute> bars, CancellationToken token);

    internal abstract Task Release(Guid id, CancellationToken token);

    public async Task ImportAsync(IReadOnlyList<string> portion, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var bars = portion.Select(line => JsonSerializer.Deserialize<Minute>(line, ResearchProtocol.Json)
            ?? throw new InvalidDataException()).ToArray();
        await SaveBars(bars, token);
    }

    public async Task Import(IEnumerable<string> lines, CancellationToken token = default)
    {
        foreach (var batch in lines.Chunk(250))
        {
            await ImportAsync(batch, token);
        }
    }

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
