using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace Simulator.Application.Storage.CandleHistory;

using Research = Simulator.Contracts.Studies.Research;

internal sealed class HistoryPreparation(IHistoryReader source)
{
    public async Task<Research> Prepare(Research run, CancellationToken token)
    {
        var revision = await source.Revision(token);
        var start = run.Conditions.Start.ToUnixTimeMilliseconds();
        var end = run.Conditions.End.ToUnixTimeMilliseconds();
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        // Хеш включает каждую ревизию, в том числе заменённые значения и перевод строки.
        async IAsyncEnumerable<Minute> Observed(string symbol, [EnumeratorCancellation] CancellationToken cancellation)
        {
            await foreach (var bar in source.Stream(symbol, 1, long.MinValue, end, revision, cancellation))
            {
                cancellation.ThrowIfCancellationRequested();
                digest.AppendData(JsonSerializer.SerializeToUtf8Bytes(bar, ResearchProtocol.Json));
                digest.AppendData("\n"u8);
                yield return bar;
            }
        }

        var gaps = new List<string>();
        foreach (var symbol in run.Instruments())
        {
            long? previous = null;
            var expected = start;
            var earlierGap = false;
            await foreach (var bar in CandleReader.Latest(Observed(symbol, token), token))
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
