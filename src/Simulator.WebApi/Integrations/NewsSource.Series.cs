using System.Globalization;
using Simulator.DatabaseHosting.Integrations;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Simulator.WebApi.Integrations;

internal sealed partial class NewsSource
{
    internal static async Task<Publication[]> SeriesAsync(HttpClient client, NewsChannel channel, RoleProjection? credentials,
        long start, long end, CancellationToken token)
    {
        var uri = new Uri(channel.Url);
        var fred = channel.Format == "fred";
        var key = fred ? credentials?.Fred : channel.Format == "bls2" ? credentials?.Bls : null;
        if (channel.Format != "bls1" && string.IsNullOrEmpty(key))
        {
            return [];
        }
        if (uri.Query.Length != 0 || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0 || uri.Scheme != "https" ||
            !uri.IsDefaultPort || (fred ? uri.IdnHost != "api.stlouisfed.org" || uri.AbsolutePath != "/fred/series/observations" :
            uri.IdnHost != "api.bls.gov" || !uri.AbsolutePath.StartsWith(
                channel.Format == "bls1" ? "/publicAPI/v1/timeseries/data/" : "/publicAPI/v2/timeseries/data/", StringComparison.Ordinal)))
        {
            throw new InvalidDataException();
        }
        using var options = JsonDocument.Parse(channel.Parameters);
        var series = fred ? options.RootElement.GetProperty("series").GetString()! : uri.Segments[^1];
        if (!Regex.IsMatch(series, "^[A-Z0-9_]{1,40}$", RegexOptions.CultureInvariant))
        {
            throw new InvalidDataException();
        }

        var from = DateTimeOffset.FromUnixTimeMilliseconds(start);
        var until = DateTimeOffset.FromUnixTimeMilliseconds(end - 1);
        string text;
        if (fred)
        {
            var query = FormattableString.Invariant(
                $"?series_id={series}&file_type=json&realtime_start={from:yyyy-MM-dd}&realtime_end={until:yyyy-MM-dd}&observation_start={from.AddYears(-1):yyyy-MM-dd}&observation_end={until:yyyy-MM-dd}");
            var url = Microsoft.AspNetCore.WebUtilities.QueryHelpers.AddQueryString(channel.Url + query, "api_key", key!);
            (text, _) = await Read(client, url, token);
        }
        else
        {
            var request = new Dictionary<string, object>
            {
                ["seriesid"] = new[] { series },
                ["startyear"] = from.ToString("yyyy", CultureInfo.InvariantCulture),
                ["endyear"] = until.ToString("yyyy", CultureInfo.InvariantCulture),
            };
            if (key != null)
            {
                request.Add("registrationkey", key);
            }
            using var response = await client.PostAsJsonAsync(new Uri(uri, "."), request, token);
            response.EnsureSuccessStatusCode();
            text = await response.Content.ReadAsStringAsync(token);
        }
        if (key != null && text.Contains(key, StringComparison.Ordinal))
        {
            throw new InvalidDataException();
        }
        using var doc = JsonDocument.Parse(text);
        var root = doc.RootElement;
        if (!fred && (root.GetProperty("status").GetString() != "REQUEST_SUCCEEDED" ||
            root.GetProperty("Results").GetProperty("series")[0].GetProperty("seriesID").GetString() != series))
        {
            throw new InvalidDataException();
        }
        var rows = fred ? root.GetProperty("observations") : root.GetProperty("Results").GetProperty("series")[0].GetProperty("data");
        var output = new List<Publication>();
        foreach (var row in rows.EnumerateArray())
        {
            var value = row.GetProperty("value").GetString();
            if (value is "." or "-")
            {
                continue;
            }
            if (!decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var numeric))
            {
                throw new InvalidDataException();
            }
            var period = fred ? row.GetProperty("date").GetString() :
                row.TryGetProperty("year", out var year) ? year.GetString() + "-" + row.GetProperty("period").GetString() : null;
            var vintage = fred ? row.GetProperty("realtime_start").GetString() : null;
            var validUntil = fred ? row.GetProperty("realtime_end").GetString() : null;
            if (fred && (!DateOnly.TryParseExact(vintage, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var first) ||
                !DateOnly.TryParseExact(validUntil, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var last) ||
                last < first || first > DateOnly.FromDateTime(until.UtcDateTime) || last < DateOnly.FromDateTime(from.UtcDateTime)))
            {
                throw new InvalidDataException();
            }
            var body = JsonSerializer.Serialize(new
            {
                provider = fred ? "ALFRED" : "BLS", agency = fred ? options.RootElement.GetProperty("agency").GetString() : "BLS",
                series, period, value = numeric, vintage, validUntil, transformation = "level",
                unit = options.RootElement.TryGetProperty("unit", out var unit) ? unit.GetString() : null,
            });
            if (key != null && body.Contains(key, StringComparison.Ordinal))
            {
                throw new InvalidDataException();
            }
            output.Add(new(channel.Id, channel.Url, series, body, channel.Name, null, Phase: "Значение ряда"));
        }
        return output.ToArray();
    }
}
