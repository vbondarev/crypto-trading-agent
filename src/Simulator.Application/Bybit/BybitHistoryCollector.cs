using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Simulator.Application.Storage;

namespace Simulator.Application.Bybit;

internal sealed class BybitHistoryCollector(HttpClient client, int candleLimit, int fundingLimit)
{
    internal const long Minute = 60_000;

    internal async Task<JsonObject> CollectAsync(BybitBacktestRequest request, string directory, CancellationToken cancellation)
    {
        var start = request.Start.ToUnixTimeMilliseconds();
        var end = request.End.ToUnixTimeMilliseconds();
        var first = request.HistoryStart.ToUnixTimeMilliseconds();
        var market = new JsonObject
        {
            [BybitContract.Symbol] = request.Symbol, ["category"] = "linear",
            [BybitContract.ContractType] = BybitContract.LinearPerpetual, [BybitContract.SettleCoin] = BybitContract.Usdt,
        };
        var instrument = await FetchAsync("instruments-info", request.Symbol, start, end, "", cancellation);
        var contract = instrument.Rows.GetArrayLength() == 1 ? instrument.Rows[0] : default;
        if (contract.ValueKind != JsonValueKind.Object
            || !Matches(contract, BybitContract.Symbol, request.Symbol) || !Matches(contract, BybitContract.ContractType, BybitContract.LinearPerpetual)
            || !Matches(contract, BybitContract.SettleCoin, BybitContract.Usdt))
        {
            throw Failure("instruments-info", request.Symbol, start, end, "unexpected contract");
        }

        var data = new JsonObject
        {
            ["instrument"] = await SaveAsync(directory, "instrument.json", instrument.Bytes, cancellation),
            ["source_interval_minutes"] = 1,
            ["minute_start_ms"] = first,
            ["trade"] = await CollectCandlesAsync("kline", request.Symbol, first, end, directory, cancellation),
            ["mark"] = await CollectCandlesAsync("mark-price-kline", request.Symbol, first, end, directory, cancellation),
            ["funding"] = await CollectFundingAsync(request.Symbol, start, end, directory, cancellation),
            ["warm"] = new JsonObject(),
        };
        return new JsonObject
        {
            ["market"] = market,
            ["period"] = new JsonObject { ["start_ms"] = start, ["end_ms"] = end },
            ["data"] = data,
            ["source"] = "https://api.bybit.com/v5/market/",
            ["retrieved_utc"] = DateTimeOffset.UtcNow,
        };
    }

    private async Task<JsonArray> CollectCandlesAsync(string endpoint, string symbol, long start, long end,
        string directory, CancellationToken cancellation)
    {
        var pages = new JsonArray();
        for (var first = start; first < end;)
        {
            var next = Math.Min(end, first + candleLimit * Minute);
            var query = FormattableString.Invariant($"&interval=1&start={first}&end={next - 1}&limit={candleLimit}");
            var page = await FetchAsync(endpoint, symbol, first, next, query, cancellation);
            var times = new HashSet<long>();
            foreach (var row in page.Rows.EnumerateArray())
            {
                if (row.ValueKind != JsonValueKind.Array || row.GetArrayLength() == 0
                    || !TryTimestamp(row[0], out var time) || time < first || time >= next
                    || time % Minute != 0 || !times.Add(time))
                {
                    throw Failure(endpoint, symbol, first, next, "invalid or duplicate candle minute");
                }
            }

            if (times.Count != (next - first) / Minute)
            {
                throw Failure(endpoint, symbol, first, next, "incomplete candles");
            }

            var name = FormattableString.Invariant($"{endpoint}-{first}.json");
            pages.Add(await SaveAsync(directory, name, page.Bytes, cancellation));
            first = next;
        }

        return pages;
    }

    private async Task<JsonArray> CollectFundingAsync(string symbol, long start, long end, string directory,
        CancellationToken cancellation)
    {
        var pages = new JsonArray();
        var exclusive = end;
        while (exclusive > start)
        {
            const string endpoint = "funding/history";
            var query = FormattableString.Invariant($"&startTime={start}&endTime={exclusive - 1}&limit={fundingLimit}");
            var page = await FetchAsync(endpoint, symbol, start, exclusive, query, cancellation);
            var times = new HashSet<long>();
            foreach (var row in page.Rows.EnumerateArray())
            {
                if (row.ValueKind != JsonValueKind.Object || !Matches(row, BybitContract.Symbol, symbol)
                    || !row.TryGetProperty("fundingRateTimestamp", out var timeValue)
                    || !TryTimestamp(timeValue, out var time) || time < start || time >= exclusive || !times.Add(time))
                {
                    throw Failure(endpoint, symbol, start, exclusive, "invalid or duplicate funding time");
                }
            }

            var name = FormattableString.Invariant($"funding-{exclusive - 1}.json");
            pages.Add(await SaveAsync(directory, name, page.Bytes, cancellation));
            if (times.Count < fundingLimit)
            {
                break;
            }

            exclusive = times.Min();
        }

        return pages;
    }

    private async Task<(byte[] Bytes, JsonElement Rows)> FetchAsync(string endpoint, string symbol, long start,
        long end, string query, CancellationToken cancellation)
    {
        var url = $"https://api.bybit.com/v5/market/{endpoint}?category=linear&symbol={Uri.EscapeDataString(symbol)}{query}";
        try
        {
            using var response = await client.GetAsync(url, cancellation).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var bytes = await response.Content.ReadAsByteArrayAsync(cancellation).ConfigureAwait(false);
            using var document = JsonDocument.Parse(bytes);
            var root = document.RootElement;
            var code = root.GetProperty("retCode").GetInt32();
            if (code != 0)
            {
                throw Failure(endpoint, symbol, start, end, $"retCode {code}");
            }

            var result = root.GetProperty("result");
            if ((result.TryGetProperty("category", out var category) && category.GetString() != "linear")
                || (result.TryGetProperty(BybitContract.Symbol, out var market) && market.GetString() != symbol))
            {
                throw Failure(endpoint, symbol, start, end, "market mismatch");
            }

            var rows = result.GetProperty("list");
            if (rows.ValueKind != JsonValueKind.Array)
            {
                throw Failure(endpoint, symbol, start, end, "expected an array");
            }

            return (bytes, rows.Clone());
        }
        catch (Exception error) when (error is HttpRequestException or IOException
            or JsonException or InvalidOperationException or KeyNotFoundException or FormatException
            || error is OperationCanceledException && !cancellation.IsCancellationRequested)
        {
            throw Failure(endpoint, symbol, start, end, error.Message, error);
        }
    }

    private static bool Matches(JsonElement row, string property, string expected) =>
        row.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() == expected;

    private static bool TryTimestamp(JsonElement value, out long time) =>
        long.TryParse(value.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out time);

    private static InvalidDataException Failure(string endpoint, string symbol, long start, long end, string reason,
        Exception? inner = null) =>
        new($"Bybit {endpoint} {symbol} [{DateTimeOffset.FromUnixTimeMilliseconds(start):O}, " +
            $"{DateTimeOffset.FromUnixTimeMilliseconds(end):O}): {reason}.", inner);

    private static async Task<JsonObject> SaveAsync(string directory, string name, byte[] bytes, CancellationToken cancellation)
    {
        await File.WriteAllBytesAsync(Path.Combine(directory, name), bytes, cancellation).ConfigureAwait(false);
        return new JsonObject { ["path"] = name, ["sha256"] = Convert.ToHexStringLower(SHA256.HashData(bytes)) };
    }
}
