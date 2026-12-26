using System.Text.Json;
using System.Xml.Linq;
using Simulator.Application.Studies;
using Simulator.WebApi.Integrations;
using Simulator.Application.Storage.News;
using Simulator.Application.Storage.Repositories;

namespace Simulator.Postgres.Tests;

// Local, explicit opt-in after publisher and usage review. Never triggered by test discovery.
internal static class FeedReview
{
    internal static async Task<int> RunAsync(string format, string url, bool sample, CancellationToken token)
    {
        var channel = new NewsChannel("review", "review", "review", "project", "primary", "review",
            format, url, "{}", Guid.NewGuid(), 0, null, "manual review");
        if (format is not ("rss" or "atom" or "html") || !NewsSource.Trusted(channel))
        {
            return 2;
        }
        try
        {
            using var client = new HttpClient(NewsTransport.Handler()) { MaxResponseContentBufferSize = 4_194_304 };
            var (text, received) = sample
                ? (await Console.In.ReadToEndAsync(token), DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())
                : await NewsSource.Read(client, url, token);
            if (format == "html")
            {
                var page = NewsSource.Parse(channel.Id, url, text,
                    new("review", "review", url, new Uri(url).Host, format, channel.Proof, "verified", null)).Single();
                Console.WriteLine(JsonSerializer.Serialize(new { sample, url, received, page.Published, length = page.Title.Length }));
                return 1; // A page snapshot does not establish a publication time.
            }
            var rejected = 0;
            var items = format == "atom" ? NewsSource.Atom(channel, text)
                : NewsSource.Parse(channel.Id, url, text, rejected: () => rejected++);
            var usable = items.Where(x => HasContent(x) && x.Published <= received).OrderBy(x => x.Published).ToArray();
            var latest = usable.LastOrDefault();
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                sample, url, format, received, rejected, total = items.Length, usable = usable.Length,
                unique = usable.Select(x => x.Url).Distinct().Count(),
                oldest = usable.FirstOrDefault()?.Published, latest = latest?.Published,
                link = latest?.Url, titleLength = latest?.Title.Length, date = latest?.Record?.PublishedAs,
                digest = latest == null ? null : ResearchStore.Hash(latest.Text)
            }));
            return latest == null ? 1 : 0;
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidDataException or System.Xml.XmlException
            or InvalidOperationException or OperationCanceledException)
        {
            Console.Error.WriteLine(ex is HttpRequestException request ? $"HTTP {request.StatusCode} {request.HttpRequestError}" : ex.GetType().Name);
            return 1;
        }
    }

    internal static bool HasContent(Publication item) => !string.IsNullOrWhiteSpace(item.Title) &&
        XElement.Parse(item.Text).Elements().Any(x =>
            x.Name.LocalName is "description" or "encoded" or "content" or "summary" && !string.IsNullOrWhiteSpace(x.Value));
}
