using System.Security.Cryptography;
using System.Text.Json;
using Simulator.Application.Storage.CandleHistory;

namespace Simulator.Application.Storage.Repositories;

internal static class MarketHistory
{
    internal static async Task<List<Minute>> Earlier(this IMarketInputs inputs, Contracts.Studies.Research run, string symbol, CandleReader history, CancellationToken token)
    {
        if (!history.Cached)
        {
            return await inputs.Earlier(run.Id, symbol, token, history.Metrics);
        }

        var stamps = await inputs.Fingerprints(run.Id, symbol, token);
        var revision = await history.Revision(token);
        var edges = MarketInput.Edges(run.Conditions.Start);
        var end = run.Conditions.Start.ToUnixTimeMilliseconds();
        end -= end % MarketInput.Hour;
        var result = new List<Minute>();
        foreach (var page in stamps)
        {
            var edge = page.Edge;
            var minutes = edge < 0 ? 1 : 60;
            CandleMetrics.Count("fingerprint.bytes", minutes, page.Bytes);
            if (edge >= -edges.Length && edge < end)
            {
                var (from, to) = edge < 0 ? edges[-1 - edge] : (edge, Math.Min(end, edge + 1000 * MarketInput.Hour));
                var rows = await history.Read(symbol, from, to, revision, token,
                    run.Conditions.End.ToUnixTimeMilliseconds(), minutes: minutes).ToArrayAsync(token);
                if (rows.Length > 0 && SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(rows, ResearchProtocol.Json)).SequenceEqual(page.Digest))
                {
                    result.AddRange(rows);
                    continue;
                }
            }

            result.AddRange(await inputs.Hours(run.Id, symbol, edge, token, history.Metrics) ?? throw new InvalidDataException());
        }
        return result;
    }
}
