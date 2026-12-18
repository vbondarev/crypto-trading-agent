using System.Globalization;
using System.Text.Json;

namespace Simulator.WebApi.Integrations;

internal sealed class BybitMinutes(IHttpClientFactory clients)
{
    private async Task<JsonElement> Request(string resource, string symbol, string query, CancellationToken token)
    {
        using var client = clients.CreateClient("bybit");
        var url = $"https://api.bybit.com/v5/market/{resource}?category=linear&symbol={Uri.EscapeDataString(symbol)}{query}";
        var answer = await client.GetFromJsonAsync<JsonElement>(url, token);
        if (answer.GetProperty("retCode").GetInt32() != 0 ||
            answer.GetProperty("result").GetProperty("category").GetString() != "linear")
        {
            throw new HttpRequestException();
        }

        return answer.GetProperty("result");
    }

    public async Task<long> Listing(string symbol, CancellationToken token)
    {
        var result = await Request("instruments-info", symbol, "", token);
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

    public async Task<List<Minute>> Page(string symbol, long from, long to, CancellationToken token)
    {
        if (Environment.GetEnvironmentVariable("CODEX_SIMULATION") == "1")
        {
            return [];
        }

        var response = await Request("kline", symbol, $"&interval=1&start={from}&end={to - 1}&limit=1000", token);
        if (response.GetProperty("symbol").GetString() != symbol)
        {
            throw new InvalidDataException();
        }

        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var rows = new SortedDictionary<long, Minute>();
        var duplicate = new HashSet<long>();
        foreach (var row in response.GetProperty("list").EnumerateArray())
        {
            decimal? Field(int index) => row.GetArrayLength() > index && row[index].ValueKind == JsonValueKind.String &&
                decimal.TryParse(row[index].GetString(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value)
                ? value : null;
            if (row.GetArrayLength() == 0 || !long.TryParse(row[0].GetString(), out var time) || time < from || time >= to)
            {
                continue;
            }

            var bar = new Minute(symbol, time, time + 60000, now, Field(1), Field(2), Field(3), Field(4), Field(5), ResearchContract.Source);
            if (!rows.TryAdd(time, bar))
            {
                duplicate.Add(time);
            }
        }

        return rows.Values.Where(x => !duplicate.Contains(x.Opened) && History.Check(x, symbol, now) == null).ToList();
    }
}
