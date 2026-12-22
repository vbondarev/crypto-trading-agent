using System.Globalization;
using System.Text.RegularExpressions;

namespace Simulator.Application.Studies;

// Объединяем разные адреса только по явной теме или совпадающим условиям объявления.
// Расписание в заголовке само по себе никогда не означает, что событие состоялось.
internal static class PublicationPhases
{
    private static readonly Regex Listing = new(
        @"^(?<venue>Bybit|OKX) (?<verb>will list|to list|has listed|listed|will delist|to delist|has delisted|delisted) " +
        @"(?<asset>[A-Z0-9]+)(?<market> spot| perpetual contract)? (?:on |at )?(?<time>\d{4}-\d\d-\d\d \d\d:\d\d) UTC$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    internal static Publication Classify(Publication item, string symbol)
    {
        if (item.Topic != null || item.Source is not ("Bybit" or "OKX"))
        {
            return item;
        }
        var match = Listing.Match(item.Title.Trim());
        if (!match.Success || !string.Equals(match.Groups["venue"].Value, item.Source, StringComparison.OrdinalIgnoreCase) ||
            !DateTimeOffset.TryParseExact(match.Groups["time"].Value, "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out var time))
        {
            return item;
        }
        var name = match.Groups["asset"].Value.ToUpperInvariant();
        if (name != symbol && name + "USDT" != symbol)
        {
            return item;
        }
        var verb = match.Groups["verb"].Value.ToUpperInvariant();
        var action = verb.Contains("DELIST", StringComparison.Ordinal) ? "delist" : "list";
        var phase = verb.EndsWith("LISTED", StringComparison.Ordinal) ? "Факт" : "Анонс";
        var market = match.Groups["market"].Value.Trim().ToUpperInvariant();
        var occurred = time.ToUnixTimeMilliseconds();
        var topic = FormattableString.Invariant($"{item.Source}/{symbol}/{market}/{action}/{occurred}");
        return item with { Topic = topic, Phase = phase, Occurred = occurred };
    }
}
