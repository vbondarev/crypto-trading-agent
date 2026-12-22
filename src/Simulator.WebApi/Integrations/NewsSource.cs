using System.Globalization;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace Simulator.WebApi.Integrations;

internal sealed class NewsSource(IHttpClientFactory? clients)
{
    internal static readonly string[] Channels = ["Bybit", "OKX", "Fed", "CPI", "Jobs", "Project"];
    private const int PageSize = 20;
    private const long Context = 168 * MarketInput.Hour;

    internal static string Address(string source, int page = 1) => source switch
    {
        "Bybit" => "https://api.bybit.com/v5/announcements/index?locale=en-US&limit=20&page=" + page.ToString(CultureInfo.InvariantCulture),
        "OKX" => "https://www.okx.com/api/v5/support/announcements?page=" + page.ToString(CultureInfo.InvariantCulture),
        "Fed" => "https://www.federalreserve.gov/feeds/press_monetary.xml",
        "CPI" => "https://www.bls.gov/feed/cpi.rss",
        "Jobs" => "https://www.bls.gov/feed/empsit.rss",
        _ => throw new InvalidDataException(),
    };

    private static bool Recoverable(Exception ex) =>
        ex is HttpRequestException or OperationCanceledException or JsonException or XmlException or InvalidDataException
            or IndexOutOfRangeException or FormatException or InvalidOperationException or KeyNotFoundException or ArgumentException or OverflowException;

    internal async Task<(Publication.Coverage Coverage, string[] ids)> Collect(string source, ProjectSourceRow[] directory,
        long start, ResearchStore store, CancellationToken token)
    {
        var ids = new HashSet<string>();
        async Task Save(Publication[] items, long received, ProjectSourceRow? entry)
        {
            ids.UnionWith(await store.Archive(items, received, token));
            if (entry != null)
            {
                await store.Observed(entry, received, token);
            }
        }
        Task Complete(long started, long completed, int pages, int publications) =>
            store.RecordCoverage(source, started, completed, pages, publications, token);
        var batch = await Load(source, directory, start, token, Save, Complete);
        return (batch.Coverage, ids.ToArray());
    }

    internal async Task<Publication.Batch> Load(string source, ProjectSourceRow[] directory, long start, CancellationToken token,
        Func<Publication[], long, ProjectSourceRow?, Task>? save = null,
        Func<long, long, int, int, Task>? complete = null)
    {
        if (clients == null)
        {
            return new([], new(source, "Синтетическая проверка без внешней сети"));
        }
        using var client = clients.CreateClient("news");
        if (source is "Bybit" or "OKX")
        {
            return await Exchange(client, source, start - Context, token, save, complete);
        }
        var items = new List<Publication>();
        var successes = new List<string>();
        var status = "Доступна часть архива, полнота не подтверждена";
        if (source == "Project" && directory.Length == 0)
        {
            return new([], new(source, "Проект не идентифицирован однозначно или адреса не проверены"));
        }
        foreach (var entry in source == "Project" ? directory : new ProjectSourceRow?[] { null })
        {
            token.ThrowIfCancellationRequested();
            if (entry != null && !NewsTransport.Trusted(entry))
            {
                status = "Часть адресов отклонена проверкой источника";
                continue;
            }
            var url = entry?.Url ?? Address(source);
            Publication[] page;
            long received;
            try
            {
                var response = await Read(client, url, token);
                received = response.Received;
                page = Parse(source, url, response.Text, entry);
                if (page.Length == 0)
                {
                    status = "Выдача пуста, полнота периода не доказана";
                    continue;
                }
                items.AddRange(page);
                successes.Add(url);
            }
            catch (Exception ex) when (!token.IsCancellationRequested && Recoverable(ex))
            {
                status = "Источник или страница недоступны, покрытие неполное.";
                continue;
            }
            if (save != null)
            {
                await save(page, received, entry);
            }
        }
        if (source is "CPI" or "Jobs" && items.Count == 0)
        {
            var series = source == "CPI" ? "CUUR0000SA0" : "CES0000000001";
            var url = "https://api.bls.gov/publicAPI/v1/timeseries/data/" + series;
            long received = 0;
            try
            {
                var response = await Read(client, url, token);
                received = response.Received;
                var text = response.Text;
                using var doc = JsonDocument.Parse(text);
                var root = doc.RootElement;
                var result = root.GetProperty("Results").GetProperty("series")[0];
                var rows = result.GetProperty("data");
                if (root.GetProperty("status").GetString() != "REQUEST_SUCCEEDED" ||
                    result.GetProperty("seriesID").GetString() != series || rows.GetArrayLength() == 0 ||
                    rows.EnumerateArray().Any(r => r.GetProperty("value").GetString() != "-" &&
                        !decimal.TryParse(r.GetProperty("value").GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out _)) ||
                    rows.EnumerateArray().All(r => r.GetProperty("value").GetString() == "-"))
                {
                    throw new InvalidDataException();
                }
                items.Add(new("BLS-Series", url, series, text, "BLS", null));
                status += " Ряд " + series + " доступен отдельно. Значения не подтверждают время релиза или его редакцию.";
            }
            catch (Exception ex) when (!token.IsCancellationRequested && Recoverable(ex))
            {
                status += " Справочный ряд BLS недоступен.";
            }
            if (items.Count != 0 && save != null)
            {
                await save(items.ToArray(), received, null);
            }
        }
        return new(items.ToArray(), new(source, status), successes.ToArray());
    }

    private static async Task<(string Text, long Received)> Read(HttpClient client, string url, CancellationToken token)
    {
        using var response = await client.GetAsync(url, token);
        response.EnsureSuccessStatusCode();
        // GetAsync завершается после буферизации всего ответа. Разбор и последующие страницы не меняют его время.
        var received = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        return (await response.Content.ReadAsStringAsync(token), received);
    }

    internal static async Task<Publication.Batch> Exchange(HttpClient client, string source, long from, CancellationToken token,
        Func<Publication[], long, ProjectSourceRow?, Task>? save = null,
        Func<long, long, int, int, Task>? complete = null)
    {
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
        budget.CancelAfter(TimeSpan.FromSeconds(90));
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
                var url = Address(source, number);
                var response = await Read(client, url, budget.Token);
                var text = response.Text;
                received = response.Received;
                page = Parse(source, url, text);
                using var doc = JsonDocument.Parse(text);
                var root = doc.RootElement;
                var bybit = source == "Bybit";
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
                        last = bybit ? (count - 1) / PageSize + 1 : count;
                        gap |= number > last || page.Length > PageSize ||
                            (bybit && number == last && page.Length != (count - 1) % PageSize + 1);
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
            gap |= fresh < page.Length || (page.Length < PageSize && number < last);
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

    internal static Publication[] Parse(string source, string address, string text, ProjectSourceRow? entry = null)
    {
        if (source is "Bybit" or "OKX")
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            bool bybit = source == "Bybit";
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
        var channel = XElement.Load(reader).Element("channel") ?? throw new InvalidDataException();
        return channel.Elements("item").Select(item =>
        {
            var url = Link(item.Element("link")?.Value, new Uri(address).Host);
            var date = item.Element("pubDate")?.Value.Replace(" GMT", " +0000", StringComparison.Ordinal)
                .Replace(" EST", " -0500", StringComparison.Ordinal).Replace(" EDT", " -0400", StringComparison.Ordinal);
            return new Publication(source, url, item.Element("title")?.Value ?? throw new InvalidDataException(),
                item.ToString(SaveOptions.DisableFormatting), item.Element("author")?.Value ?? channel.Element("title")?.Value ?? source,
                DateTimeOffset.TryParse(date, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)
                    ? at.ToUnixTimeMilliseconds() : null, entry?.Symbol, Identity: entry?.Asset);
        }).ToArray();
    }

    private static string Link(string? value, string host) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == "https" && uri.IsDefaultPort &&
        uri.UserInfo.Length == 0 && uri.Host == host ? uri.AbsoluteUri : throw new InvalidDataException();
}
