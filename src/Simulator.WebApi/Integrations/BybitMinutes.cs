using System.Globalization;
using System.Text.Json;

namespace Simulator.WebApi.Integrations;

internal sealed class BybitMinutes(IHttpClientFactory clients)
{
    private async Task<(JsonElement Result, long Snapshot)> Request(string resource, string symbol, string query, CancellationToken token)
    {
        using var client = clients.CreateClient("bybit");
        var url = $"https://api.bybit.com/v5/market/{resource}?category=linear&symbol={Uri.EscapeDataString(symbol)}{query}";
        var requested = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var answer = await client.GetFromJsonAsync<JsonElement>(url, token);
        if (answer.GetProperty("retCode").GetInt32() != 0 ||
            answer.GetProperty("result").GetProperty("category").GetString() != "linear")
        {
            throw new HttpRequestException();
        }

        var snapshot = answer.TryGetProperty("time", out var stamp) ? Math.Min(requested, stamp.GetInt64()) : requested;
        return (answer.GetProperty("result"), snapshot);
    }

    public async Task<long> Listing(string symbol, CancellationToken token)
    {
        var (result, _) = await Request("instruments-info", symbol, "", token);
        foreach (var item in result.GetProperty("list").EnumerateArray())
        {
            if (item.GetProperty("symbol").GetString() == symbol &&
                item.GetProperty("contractType").GetString() == "LinearPerpetual" &&
                item.GetProperty("settleCoin").GetString() == "USDT")
            {
                return long.Parse(item.GetProperty("launchTime").GetString()!, CultureInfo.InvariantCulture);
            }
        }

        throw new InvalidDataException();
    }

    public async Task<List<Minute>> Page(string symbol, long from, long to, CancellationToken token,
        Dictionary<long, string>? defects = null, int minutes = 1)
    {
        if (Environment.GetEnvironmentVariable("CODEX_SIMULATION") == "1")
        {
            return [];
        }

        var (response, snapshot) = await Request("kline", symbol, $"&interval={minutes}&start={from}&end={to - 1}&limit=1000", token);
        if (response.GetProperty("symbol").GetString() != symbol)
        {
            throw new InvalidDataException();
        }

        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var rows = new SortedDictionary<long, Minute>();
        var rejected = defects ?? new Dictionary<long, string>();
        foreach (var row in response.GetProperty("list").EnumerateArray())
        {
            decimal? Field(int index) => row.GetArrayLength() > index && row[index].ValueKind == JsonValueKind.String &&
                decimal.TryParse(row[index].GetString(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value)
                ? value : null;
            if (row.GetArrayLength() == 0 || !long.TryParse(row[0].GetString(), out var time) || time < from || time >= to)
            {
                continue;
            }

            var bar = new Minute(symbol, time, time + minutes * 60000L, now, Field(1), Field(2), Field(3), Field(4), Field(5), minutes == 1 ? ResearchContract.Source : MarketInput.HourSource);
            if (!rows.TryAdd(time, bar))
            {
                rejected[time] = "повторяющаяся свеча";
            }
            else if (bar.Closed > snapshot)
            {
                rejected[time] = "свеча ещё не была закрыта на момент запроса";
            }
            else if (MarketInput.Check(bar, symbol, now, minutes) is { } problem)
            {
                rejected[time] = problem;
            }
        }

        return rows.Values.Where(x => !rejected.ContainsKey(x.Opened)).ToList();
    }
}
