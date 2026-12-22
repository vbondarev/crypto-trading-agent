using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace Simulator.WebApi.Integrations;

internal sealed partial class NewsSource
{
    internal int SourceLimit => limits?.Sources ?? 0;
    internal int ModelLimit => limits?.ModelItems ?? 0;
    internal long Context => (limits?.ContextHours ?? 0) * MarketInput.Hour;
    internal long PublisherRequests;

    internal async Task<Publication.Coverage[]> AcquireAsync(NewsSelection selection, long from, long end, CancellationToken token)
    {
        if (selection.Channels.Length == 0 || limits == null)
        {
            return [new("—", "Нет допущенных источников для выбранного рынка")];
        }
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(limits.OperationSeconds));
        using var slots = new SemaphoreSlim(limits.Parallelism);
        return await Task.WhenAll(selection.Channels.Select(async channel =>
        {
            try
            {
                await slots.WaitAsync(deadline.Token);
                try
                {
                    return archive == null
                        ? await CollectAsync(selection, channel, from, end, deadline.Token)
                        : await archive.AcquireAsync(selection, channel, from, end, CollectAsync, deadline.Token);
                }
                finally
                {
                    slots.Release();
                }
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                return new Publication.Coverage(channel.Id, "Истёк бюджет загрузки, возможен пробел");
            }
        }));
    }

    internal async Task<NewsDay?> ReadAsync(NewsSelection selection, NewsChannel channel, long start, long end, CancellationToken token)
    {
        if (archive == null || channel.Epoch == 0)
        {
            return new([], [], []);
        }
        return await archive.RangeAsync(selection, channel, start, end, token);
    }

    internal static bool Trusted(NewsChannel channel) => channel.Permitted();

    internal async Task<Publication.Coverage> CollectAsync(NewsSelection selection, NewsChannel channel,
        long start, long end, CancellationToken token)
    {
        var id = channel.Id;
        if (clients == null)
        {
            return new(id, "Синтетическая проверка без внешней сети");
        }
        if (!Trusted(channel) || archive == null || limits == null)
        {
            return new(id, "Недопустимый канал");
        }
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var prior = await archive.RangeAsync(selection, channel, start, end, true, token);
        if (prior == null)
        {
            return new(id, "Требуется обновить выбор");
        }
        var gaps = Missing(prior, start, end, now);
        if (gaps.Count == 0)
        {
            return new(id, "Подтверждённый интервал архива", start, end);
        }
        // Indexes and feeds cannot bound both ends. Traverse once down to the earliest gap.
        if (channel.Format is not ("register" or "fred" or "bls1" or "bls2"))
        {
            return await LoadGapAsync(selection, channel, gaps[0].From, end, token);
        }
        var reports = new List<string>();
        foreach (var gap in gaps)
        {
            var report = await LoadGapAsync(selection, channel, gap.From, gap.Until, token);
            reports.Add(report.Status);
        }
        return new(id, string.Join(" · ", reports));
    }

    internal static List<(long From, long Until)> Missing(NewsDay prior, long start, long end, long now)
    {
        var gaps = new List<(long, long)>();
        var cursor = start;
        foreach (var scan in prior.Coverage.Where(x => x.Complete && x.Expires > now && x.Observed <= now &&
            x.From < end && x.Until > start).OrderBy(x => x.From))
        {
            if (scan.From > cursor)
            {
                gaps.Add((cursor, scan.From));
            }
            cursor = Math.Max(cursor, scan.Until);
        }
        if (cursor < end)
        {
            gaps.Add((cursor, end));
        }
        return gaps;
    }

    private async Task<Publication.Coverage> LoadGapAsync(NewsSelection selection, NewsChannel channel,
        long from, long end, CancellationToken token)
    {
        var id = channel.Id;
        if (clients == null || archive == null || limits == null)
        {
            throw new InvalidOperationException();
        }
        using var client = clients.CreateClient("news");
        var pages = 0;
        var count = 0;
        async Task Save(Publication[] items, long received, ProjectSourceRow? unused)
        {
            pages++;
            count += items.Length;
            var versions = items.Select(x => channel.Format is "bybit" or "okx" ? PublicationPhases.ClassifyPublic(x) : x)
                .Select(x => new Publication.Revision(
                ResearchStore.Hash(JsonSerializer.Serialize(x, ResearchStore.Json)), x, received, received,
                "Первое наблюдение этой редакции в архиве")).ToArray();
            var claims = versions.Where(x => !channel.Trial && channel.Purpose == "primary" && x.Item.Published <= received &&
                x.Item.Phase is "Анонс" or "Сообщение" or "Факт" or "Перенос" && x.Item.Title.Length > 0)
                .Select(x => new NewsDay.Claim(x.Id, x.Id, channel.Publisher, x.Item.Title, channel.Asset ?? channel.Topic,
                    x.Item.Phase, x.Item.Published!.Value, received, null, false));
            if (versions.Length > 0 && await archive.RecordAsync(selection, channel,
                new([.. versions], [.. claims], []), token) == null)
            {
                throw new InvalidDataException();
            }
        }

        async Task Before(CancellationToken ct)
        {
            if (!await archive.CurrentAsync(selection, channel, ct))
            {
                throw new InvalidDataException();
            }
            Interlocked.Increment(ref PublisherRequests);
        }

        var status = "Полнота редакций не подтверждена";
        try
        {
            if (channel.Format is "bybit" or "okx")
            {
                async Task Complete(long started, long completed, int totalPages, int total)
                {
                    // A complete traversal of an index proves a single observation, never an entire day.
                    await archive.RecordAsync(selection, channel, new([], [],
                        [new(completed, completed + 1, completed, completed, true, "Обход индекса", totalPages, total)]), token);
                }
                status = (await Exchange(client, channel, limits, from, token, Save, Complete, Before)).Coverage.Status;
            }
            else if (channel.Format == "register")
            {
                var previous = new HashSet<string>();
                for (var page = 1; page <= limits.Pages && count < limits.Items; page++)
                {
                    await Before(token);
                    var response = await Read(client, RegisterAddress(channel, from, end) + "&page=" + page, token);
                    using var json = JsonDocument.Parse(response.Text);
                    var results = Register(channel, response.Text);
                    var fresh = results.Where(x => previous.Add(x.Url)).ToArray();
                    if (fresh.Length == 0)
                    {
                        status = results.Length == 0 ? "Пустая выдача реестра" : "Повтор страницы реестра";
                        break;
                    }
                    var remaining = limits.Items - count;
                    await Save(fresh.Take(remaining).ToArray(), response.Received, null);
                    status = "Выдача реестра ограничена, полнота не подтверждена";
                    if (fresh.Length < results.Length || fresh.Length > remaining)
                    {
                        break;
                    }
                    if (json.RootElement.TryGetProperty("total_pages", out var total) && total.TryGetInt32(out var last) && page >= last)
                    {
                        status = "Достигнут конец реестра, времена редакций не доказаны";
                        break;
                    }
                }
            }
            else
            {
                var credentials = database?.Credentials;
                if ((channel.Format == "fred" && credentials?.Fred == null) ||
                    (channel.Format == "bls2" && credentials?.Bls == null))
                {
                    return new(id, "Для этого канала требуется ключ");
                }
                await Before(token);
                Publication[] items;
                if (channel.Format is "fred" or "bls1" or "bls2")
                {
                    items = await SeriesAsync(client, channel, credentials, from, end, token);
                    status = "Справочный ряд, внутридневное время публикации не доказано";
                }
                else
                {
                    var url = channel.Url;
                    var response = await Read(client, url, token);
                    using var parameters = JsonDocument.Parse(channel.Parameters);
                    var articleHost = parameters.RootElement.TryGetProperty("articleHost", out var host) ? host.GetString() : null;
                    items = channel.Format switch
                    {
                        "atom" => Atom(channel, response.Text),
                        "html" => Parse(id, url, response.Text, new("", "", url, new Uri(url).Host, "html", channel.Proof, "verified", null)),
                        _ => Parse(id, url, response.Text, articleHost: articleHost,
                            rejected: () => status = "Часть записей отклонена при проверке ссылок и заголовков"),
                    };
                    if (channel.Format == "html")
                    {
                        status = "Снимок страницы, историческая полнота не установлена";
                    }
                }
                if (items.Length > limits.Items)
                {
                    status = "Выдача ограничена числом материалов";
                }
                await Save(items.Take(limits.Items).ToArray(), DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), null);
            }
        }
        catch (Exception error) when (!token.IsCancellationRequested && Recoverable(error))
        {
            status = error switch
            {
                HttpRequestException { StatusCode: { } code } => $"HTTP {(int)code}",
                HttpRequestException http => $"Ошибка соединения ({http.HttpRequestError})",
                OperationCanceledException => "Истёк срок запроса к источнику",
                XmlException => "Некорректный или неподдерживаемый XML",
                JsonException => "Некорректный или неподдерживаемый JSON",
                _ => "Ошибка проверки материала (" + error.GetType().Name + ")",
            };
        }
        var observed = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        await archive.RecordAsync(selection, channel, new([], [],
            [new(from, end, observed, observed, false, status, pages, count)]), token);
        return new(id, $"{status}. Страниц {pages}, материалов {count}");
    }

    private static string RegisterAddress(NewsChannel channel, long from, long end)
    {
        using var doc = JsonDocument.Parse(channel.Parameters);
        var size = doc.RootElement.GetProperty("pageSize").GetInt32();
        if (size is < 1 or > 1000)
        {
            throw new InvalidDataException();
        }
        return channel.Url + FormattableString.Invariant(
            $"?conditions[agencies][]=securities-and-exchange-commission&conditions[publication_date][gte]={DateTimeOffset.FromUnixTimeMilliseconds(from):yyyy-MM-dd}&conditions[publication_date][lte]={DateTimeOffset.FromUnixTimeMilliseconds(end - 1):yyyy-MM-dd}&per_page={size}");
    }

    private static Publication[] Register(NewsChannel channel, string text)
    {
        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.GetProperty("results").EnumerateArray().Select(item =>
            new Publication(channel.Id, Link(item.GetProperty("html_url").GetString(), "www.federalregister.gov"),
                item.GetProperty("title").GetString()!, item.GetRawText(), channel.Name, null,
                Phase: "Запись реестра", Identity: item.GetProperty("document_number").GetString())).ToArray();
    }

    private static Publication[] Atom(NewsChannel channel, string text)
    {
        using var input = new StringReader(text.TrimStart('\uFEFF'));
        using var reader = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        XNamespace atom = "http://www.w3.org/2005/Atom";
        var feed = XElement.Load(reader);
        return feed.Elements(atom + "entry").Select(x => new Publication(channel.Id,
            Link(x.Elements(atom + "link").First(l => l.Attribute("rel")?.Value is null or "alternate").Attribute("href")?.Value,
                new Uri(channel.Url).Host), x.Element(atom + "title")?.Value ?? throw new InvalidDataException(),
            x.ToString(SaveOptions.DisableFormatting), channel.Name,
            DateTimeOffset.TryParse(x.Element(atom + "published")?.Value, out var at) ? at.ToUnixTimeMilliseconds() : null)).ToArray();
    }
}
