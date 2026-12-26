using System.Globalization;
using Simulator.WebApi.Configuration;
using Simulator.Application.Storage.News;

namespace Simulator.Postgres.Tests;

internal static class NewsFixture
{
    internal static readonly string[] Channels = ["Bybit", "OKX", "Fed", "CPI", "Jobs", "Project"];

    internal static string Address(string source, int page = 1) => source switch
    {
        "Bybit" => "https://api.bybit.com/v5/announcements/index?locale=en-US&limit=20&page=" + page.ToString(CultureInfo.InvariantCulture),
        "OKX" => "https://www.okx.com/api/v5/support/announcements?page=" + page.ToString(CultureInfo.InvariantCulture),
        "Fed" => "https://www.federalreserve.gov/feeds/press_monetary.xml",
        "CPI" => "https://www.bls.gov/feed/cpi.rss",
        "Jobs" => "https://www.bls.gov/feed/empsit.rss",
        _ => throw new InvalidDataException(),
    };

    internal static NewsOptions Limits => new()
    {
        CacheEnabled = false, RequestSeconds = 5, OperationSeconds = 90, ResponseBytes = 4194304,
        Pages = 500, Items = 10000, ModelItems = 20, ContextHours = 168, Sources = 128, Parallelism = 4,
    };

    internal static NewsChannel Exchange(string source) => new(source, source, source, "crypto", "primary", "exchange",
        source.ToLowerInvariant(), Address(source).Split("limit=")[0].TrimEnd('&').Split("?page=")[0],
        """{"pageSize":20}""", Guid.NewGuid(), 0, null, "test");
}
