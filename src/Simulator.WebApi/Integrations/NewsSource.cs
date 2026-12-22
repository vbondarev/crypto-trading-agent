using System.Globalization;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace Simulator.WebApi.Integrations;

internal sealed partial class NewsSource(IHttpClientFactory? clients, NewsOptions? limits = null, NewsCache? archive = null, PostgresOptions? database = null)
{
    private static bool Recoverable(Exception ex) =>
        ex is HttpRequestException or OperationCanceledException or JsonException or XmlException or InvalidDataException
            or IndexOutOfRangeException or FormatException or InvalidOperationException or KeyNotFoundException or ArgumentException or OverflowException;

    private static async Task<(string Text, long Received)> Read(HttpClient client, string url, CancellationToken token)
    {
        using var response = await client.GetAsync(url, token);
        response.EnsureSuccessStatusCode();
        // GetAsync завершается после буферизации всего ответа. Разбор и последующие страницы не меняют его время.
        var received = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        return (await response.Content.ReadAsStringAsync(token), received);
    }

    internal static async Task<Publication.Batch> Exchange(HttpClient client, NewsChannel channel, NewsOptions options, long from, CancellationToken token,
        Func<Publication[], long, ProjectSourceRow?, Task>? save = null,
        Func<long, long, int, int, Task>? complete = null, Func<CancellationToken, Task>? before = null)
    {
        var source = channel.Id;
        using var parameters = JsonDocument.Parse(channel.Parameters);
        var pageSize = parameters.RootElement.GetProperty("pageSize").GetInt32();
        if (pageSize is < 1 or > 1000)
        {
            throw new InvalidDataException();
        }
        var items = new Dictionary<string, Publication>();
        var seen = new HashSet<string>();
        var oldPages = 0;
        var started = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var previous = started;
        int? declared = null;
        var finished = false;
        var pages = 0;
        var gap = false;
        var status = "Истёк бюджет запроса";
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromSeconds(options.OperationSeconds));
        for (var number = 1; ; number++)
        {
            token.ThrowIfCancellationRequested();
            long received;
            Publication[] page;
            var last = int.MaxValue;
            try
            {
                if (number > 1)
                {
                    await Task.Delay(250, budget.Token);
                }
                if (number > options.Pages || items.Count >= options.Items)
                {
                    status = "Достигнут лимит выдачи";
                    gap = true;
                    break;
                }
                var separator = channel.Url.Contains('?') ? "&" : "?";
                var size = channel.Format == "bybit" ? $"limit={pageSize}&" : "";
                var url = channel.Url + separator + size + "page=" + number.ToString(CultureInfo.InvariantCulture);
                if (before != null)
                {
                    await before(budget.Token);
                }
                var response = await Read(client, url, budget.Token);
                var text = response.Text;
                received = response.Received;
                page = Parse(channel.Format == "bybit" ? "Bybit" : "OKX", url, text)
                    .Select(x => x with { Source = source }).ToArray();
                if (page.Length > options.Items - items.Count)
                {
                    gap = true;
                    page = page.Take(options.Items - items.Count).ToArray();
                }
                using var doc = JsonDocument.Parse(text);
                var root = doc.RootElement;
                var bybit = channel.Format == "bybit";
                var meta = bybit ? root.GetProperty("result") : root.GetProperty("data").EnumerateArray().FirstOrDefault();
                pages = number;
                if (meta.ValueKind == JsonValueKind.Object && meta.TryGetProperty(bybit ? "total" : "totalPage", out var total) &&
                    int.TryParse(total.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var count))
                {
                    declared ??= count;
                    gap |= declared != count;
                    if (count == 0)
                    {
                        finished = number == 1 && page.Length == 0;
                        if (page.Length != 0)
                        {
                            gap = true;
                            last = number;
                        }
                        else
                        {
                            status = finished ? "Подтверждён пустой список" : "Счётчик расходится с выдачей";
                            gap |= !finished;
                            break;
                        }
                    }
                    else
                    {
                        last = bybit ? (count - 1) / pageSize + 1 : count;
                        gap |= number > last || page.Length > pageSize ||
                            (bybit && number == last && page.Length != (count - 1) % pageSize + 1);
                    }
                }
                else
                {
                    gap = true;
                }
                if (page.Length == 0)
                {
                    status = number == 1 ? "Пустая выдача" : "Конец выдачи";
                    gap = true;
                    break;
                }
            }
            catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
            {
                status = "Лимит запросов источника";
                break;
            }
            catch (Exception ex) when (!token.IsCancellationRequested && Recoverable(ex))
            {
                status = budget.IsCancellationRequested ? status : "Ошибка чтения страницы";
                break;
            }
            if (save != null)
            {
                await save(page, received, null);
            }
            var fresh = 0;
            foreach (var pub in page)
            {
                items.TryAdd(ResearchStore.Hash(pub.Text), pub);
                if (seen.Add(pub.Url))
                {
                    fresh++;
                }
            }
            if (fresh == 0)
            {
                status = "Повтор страницы";
                break;
            }
            var newest = page.Max(p => p.Published!.Value);
            gap |= fresh < page.Length || (page.Length < pageSize && number < last);
            foreach (var item in page)
            {
                gap |= item.Published == null || item.Published > previous;
                previous = item.Published ?? previous;
            }
            // Одна старая запись недостаточна. Bybit закрепляет объявления, OKX учитывает businessPTime.
            oldPages = newest < from ? oldPages + 1 : 0;
            if (number >= last || oldPages >= 2)
            {
                finished = number == last;
                status = number >= last ? "Достигнут конец списка" : "Две страницы старше границы предыстории";
                break;
            }
        }
        token.ThrowIfCancellationRequested();
        if (gap)
        {
            status += ". Возможны пропуски или нарушение порядка";
        }
        // Доказательство охватывает только этот обход индекса, не доступность старых редакций.
        var completed = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (complete != null && finished && !gap && completed >= started && !budget.IsCancellationRequested)
        {
            await complete(started, completed, pages, seen.Count);
        }
        return new(items.Values.ToArray(), new(source, status + ". Полнота редакций не доказана"));
    }

    internal static Publication[] Parse(string source, string address, string text, ProjectSourceRow? entry = null, string? articleHost = null, Action? rejected = null)
    {
        if (source is "Bybit" or "OKX")
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            var bybit = source == "Bybit";
            if (root.GetProperty(bybit ? "retCode" : "code").ToString() != "0")
            {
                throw new InvalidDataException();
            }
            if (!bybit && root.GetProperty("data").GetArrayLength() == 0)
            {
                return [];
            }
            var list = bybit ? root.GetProperty("result").GetProperty("list") : root.GetProperty("data")[0].GetProperty("details");
            return list.EnumerateArray().Select(item =>
            {
                var url = Link(item.GetProperty("url").GetString(), bybit ? "announcements.bybit.com" : "www.okx.com");
                var at = long.Parse(item.GetProperty(bybit ? "publishTime" : "pTime").ToString(), CultureInfo.InvariantCulture);
                if (at is <= 0 or > 253402300799999)
                {
                    throw new InvalidDataException();
                }
                var title = item.GetProperty("title").GetString() ?? throw new InvalidDataException();
                var announced = title.Contains(" will ", StringComparison.OrdinalIgnoreCase) ||
                    title.Contains(" to list ", StringComparison.OrdinalIgnoreCase) ||
                    title.Contains(" to delist ", StringComparison.OrdinalIgnoreCase);
                return new Publication(source, url, title, item.GetRawText(), source, at, Phase: announced ? "Анонс" : "Сообщение");
            }).ToArray();
        }
        if (entry?.Format == "html")
        {
            var title = System.Text.RegularExpressions.Regex.Match(text, @"<title>\s*([^<]{1,500})</title>",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(200)).Groups[1].Value.Trim();
            if (title.Length == 0 || title.Contains("not found", StringComparison.OrdinalIgnoreCase) ||
                title.Contains("404", StringComparison.Ordinal) || title.Contains("access denied", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException();
            }
            return [new(source, address, System.Net.WebUtility.HtmlDecode(title), text, entry.Host, null,
                entry.Symbol, Phase: "Снимок страницы", Identity: entry.Asset)];
        }
        using var input = new StringReader(text.TrimStart('\uFEFF'));
        using var reader = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        var feedRoot = XElement.Load(reader);
        XNamespace rss = feedRoot.Name == XName.Get("RDF", "http://www.w3.org/1999/02/22-rdf-syntax-ns#")
            ? "http://purl.org/rss/1.0/" : "";
        var channel = feedRoot.Element(rss + "channel") ?? throw new InvalidDataException();
        var parent = rss == XNamespace.None ? channel : feedRoot;
        var host = new Uri(address).IdnHost;
        var entries = new List<Publication>();
        foreach (var item in parent.Elements(rss + "item"))
        {
            var link = item.Element(rss + "link")?.Value;
            var allowed = articleHost != null && Uri.TryCreate(link, UriKind.Absolute, out var candidate) &&
                candidate.IdnHost == articleHost ? articleHost : host;
            string url;
            try
            {
                url = Link(link, allowed);
                if (string.IsNullOrWhiteSpace(item.Element(rss + "title")?.Value))
                {
                    throw new InvalidDataException();
                }
            }
            catch (InvalidDataException) when (rejected != null)
            {
                rejected();
                continue;
            }
            var date = item.Element(rss + "pubDate")?.Value.Replace(" GMT", " +0000", StringComparison.Ordinal)
                .Replace(" EST", " -0500", StringComparison.Ordinal).Replace(" EDT", " -0400", StringComparison.Ordinal);
            entries.Add(new Publication(source, url, item.Element(rss + "title")?.Value ?? throw new InvalidDataException(),
                item.ToString(SaveOptions.DisableFormatting), item.Element("author")?.Value ?? channel.Element(rss + "title")?.Value ?? source,
                DateTimeOffset.TryParse(date, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)
                    ? at.ToUnixTimeMilliseconds() : null, entry?.Symbol, Identity: entry?.Asset));
        }
        return entries.ToArray();
    }

    private static string Link(string? value, string host) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == "https" && uri.IsDefaultPort &&
        uri.UserInfo.Length == 0 && uri.Host == host ? uri.AbsoluteUri : throw new InvalidDataException();
}
