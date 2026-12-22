using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Simulator.Application.Studies;

internal static class PublicationPhases
{
    private const string Timestamp = @"\d{4}-\d\d-\d\d \d\d:\d\d";
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;

    private static readonly Regex Listing = new(
        @"^(?<venue>Bybit|OKX) (?<verb>will list|to list|has listed|listed|will delist|to delist|has delisted|delisted) " +
        @"(?<asset>[A-Z0-9]+)(?<market> spot| perpetual contract)? (?:on |at )?(?<time>" + Timestamp + @") UTC$", Options);

    private static readonly Regex Reschedule = new(
        @"^(?<venue>Bybit|OKX) (?:reschedules|postpones) (?<asset>[A-Z0-9]+)(?<market> spot| perpetual contract) " +
        @"(?<verb>listing|delisting) from (?<old>" + Timestamp + @") UTC to (?<time>" + Timestamp + @") UTC$", Options);

    private static bool ParseTime(string value, out DateTimeOffset time) =>
        DateTimeOffset.TryParseExact(value, "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out time);

    // Площадка торгов и канал публикации могут различаться. В ключе остаётся площадка из сообщения.
    private static string Topic(Match match, string symbol, long occurred)
    {
        var venue = match.Groups["venue"].Value.ToUpperInvariant();
        var market = match.Groups["market"].Value.Trim().ToUpperInvariant();
        var action = match.Groups["verb"].Value.Contains("delist", StringComparison.OrdinalIgnoreCase) ? "delist" : "list";
        return FormattableString.Invariant($"{venue}/{symbol}/{market}/{action}/{occurred}");
    }

    internal static Publication ClassifyPublic(Publication item)
    {
        var match = Listing.Match(item.Title.Trim());
        if (!match.Success)
        {
            match = Reschedule.Match(item.Title.Trim());
        }
        if (!match.Success)
        {
            return item;
        }
        var asset = match.Groups["asset"].Value.ToUpperInvariant();
        var symbol = asset.EndsWith("USDT", StringComparison.Ordinal) ? asset : asset + "USDT";
        return Classify(item, symbol, exchange: true) with { Asset = symbol };
    }

    internal static Publication Classify(Publication item, string symbol, bool exchange = false)
    {
        if (item.Topic != null || !exchange && item.Source is not ("Bybit" or "OKX" or "Project"))
        {
            return item;
        }
        var match = Listing.Match(item.Title.Trim());
        if (!match.Success)
        {
            match = Reschedule.Match(item.Title.Trim());
        }
        if (!match.Success || !ParseTime(match.Groups["time"].Value, out var time))
        {
            return item;
        }
        var name = match.Groups["asset"].Value.ToUpperInvariant();
        if (name != symbol && name + "USDT" != symbol)
        {
            return item;
        }
        var occurred = time.ToUnixTimeMilliseconds();
        var phase = match.Groups["verb"].Value.EndsWith("listed", StringComparison.OrdinalIgnoreCase) ? "Факт" : "Анонс";
        if (match.Groups["old"].Success)
        {
            if (!ParseTime(match.Groups["old"].Value, out var old) || old == time)
            {
                return item;
            }
            phase = "Перенос";
        }
        return item with { Topic = Topic(match, symbol, occurred), Phase = phase, Occurred = occurred };
    }

    // Ссылка из RSS используется только для сопоставления с уже допущенным первоисточником.
    private static string? Permalink(Publication item)
    {
        if (item.Source != "Project" || !item.Text.StartsWith("<item", StringComparison.Ordinal))
        {
            return null;
        }
        try
        {
            using var input = new StringReader(item.Text);
            using var reader = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            var guid = XElement.Load(reader).Element("guid");
            return guid != null && guid.Attribute("isPermaLink")?.Value is null or "true" ? guid.Value.Trim() : null;
        }
        catch (XmlException)
        {
            return null;
        }
    }

    internal static IEnumerable<IGrouping<string, Publication.Revision>> Group(Publication.Revision[] permitted, string symbol)
    {
        // Объединение по времени до и после переноса учитывает цепочки и не зависит от порядка получения.
        var links = new Dictionary<string, string>(StringComparer.Ordinal);
        string Root(string key)
        {
            while (links.TryGetValue(key, out var next))
            {
                key = next;
            }
            return key;
        }
        void Link(string first, string second)
        {
            var a = Root(first);
            var b = Root(second);
            if (a != b)
            {
                links[a] = b;
            }
        }

        var titles = permitted.Select(x => (x.Item.Url, x.Item.Title)).ToHashSet();
        foreach (var revision in permitted)
        {
            var item = revision.Item;
            var url = "url:" + item.Url;
            if (item.Topic != null)
            {
                Link(url, "topic:" + item.Topic);
            }
            if (item.Phase == "Перенос")
            {
                var match = Reschedule.Match(item.Title.Trim());
                if (match.Success && ParseTime(match.Groups["old"].Value, out var previous))
                {
                    Link(url, "topic:" + Topic(match, symbol, previous.ToUnixTimeMilliseconds()));
                }
            }
            if (Permalink(item) is { } original && titles.Contains((original, item.Title)))
            {
                Link(url, "url:" + original);
            }
        }
        return permitted.GroupBy(x => Root("url:" + x.Item.Url));
    }
}
