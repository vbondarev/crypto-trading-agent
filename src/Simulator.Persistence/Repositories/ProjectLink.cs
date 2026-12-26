using System.Globalization;

namespace Simulator.Persistence.Repositories;

internal static class ProjectLink
{
    internal static string Asset(long id) => FormattableString.Invariant($"coin:{id}");

    internal static bool MatchesHost(string host, string url)
    {
        // Сравнивается третий сегмент без нормализации URI, включая порт и скобки IPv6.
        var parts = url.Split('/', 4);
        var address = parts.Length >= 3 ? parts[2] : "";
        var casing = CultureInfo.GetCultureInfo("en-US").TextInfo;
        return casing.ToLower(host) == casing.ToLower(address);
    }
}
