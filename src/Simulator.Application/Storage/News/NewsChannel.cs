using System.Text.Json;

namespace Simulator.Application.Storage.News;

internal sealed record NewsChannel(
    string Id, string Publisher, string Name, string Category, string Purpose, string Topic,
    string Format, string Url, string Parameters, Guid Revision, long Epoch, string? Asset, string Proof, string Competence = "", bool Trial = false, string Limitations = "")
{
    // Историческая запись в каталоге не отменяет ограничения издателя.
    internal static bool Restricted(string host)
    {
        var name = host.TrimEnd('.');
        return IsDomain("ethereum.org") || IsDomain("tether.io") || IsDomain("tether.to");

        bool IsDomain(string domain) => name.Equals(domain, StringComparison.OrdinalIgnoreCase)
            || name.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase);
    }

    internal bool Permitted()
    {
        if (string.IsNullOrWhiteSpace(Topic) || !ParametersValid() || string.IsNullOrWhiteSpace(Proof) || !Uri.TryCreate(Url, UriKind.Absolute, out var address) ||
            Restricted(address.IdnHost) || Url != address.AbsoluteUri || address.Scheme != "https" || !address.IsDefaultPort ||
            address.UserInfo.Length > 0 || address.Fragment.Length > 0 || address.HostNameType != UriHostNameType.Dns ||
            !address.IdnHost.Contains('.') || address.IdnHost.EndsWith('.') ||
            address.IdnHost.EndsWith(".localhost", StringComparison.Ordinal) ||
            address.IdnHost.EndsWith(".local", StringComparison.Ordinal) ||
            address.Query.Length > 0 && !(Format == "bybit" && address.Query == "?locale=en-US"))
        {
            return false;
        }
        return Format switch
        {
            "bybit" => address.IdnHost == "api.bybit.com" && address.AbsolutePath == "/v5/announcements/index",
            "okx" => address.IdnHost == "www.okx.com" && address.AbsolutePath == "/api/v5/support/announcements",
            "register" => address.IdnHost == "www.federalregister.gov" && address.AbsolutePath == "/api/v1/documents.json",
            "bls1" or "bls2" => address.IdnHost == "api.bls.gov" &&
                address.AbsolutePath.StartsWith(Format == "bls1" ? "/publicAPI/v1/timeseries/data/" :
                    "/publicAPI/v2/timeseries/data/", StringComparison.Ordinal),
            "fred" => address.IdnHost == "api.stlouisfed.org" && address.AbsolutePath == "/fred/series/observations",
            "html" or "rss" or "atom" => true,
            _ => false,
        };
    }

    private bool ParametersValid()
    {
        try
        {
            using var document = JsonDocument.Parse(Parameters);
            var options = document.RootElement;
            if (options.ValueKind != JsonValueKind.Object)
            {
                return false;
            }
            if (Format is "bybit" or "okx" or "register")
            {
                return options.TryGetProperty("pageSize", out var size) && size.ValueKind == JsonValueKind.Number &&
                    size.TryGetInt32(out var value) && value is >= 1 and <= 1000;
            }
            if (Format == "fred")
            {
                return options.TryGetProperty("series", out var series) && series.ValueKind == JsonValueKind.String &&
                    series.GetString() is { Length: > 0 and <= 40 } name &&
                    name.All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c) || c == '_') &&
                    options.TryGetProperty("agency", out var agency) && agency.ValueKind == JsonValueKind.String &&
                    !string.IsNullOrWhiteSpace(agency.GetString());
            }
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
