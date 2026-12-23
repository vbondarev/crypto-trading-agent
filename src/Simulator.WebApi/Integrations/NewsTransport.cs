using System.Net;
using System.Net.Sockets;

namespace Simulator.WebApi.Integrations;

internal static class NewsTransport
{
    internal static bool Trusted(ProjectSourceRow item) => item.Status == "verified" &&
        !string.IsNullOrWhiteSpace(item.Asset) && !string.IsNullOrWhiteSpace(item.Proof) && item.Format is "html" or "rss" &&
        Uri.TryCreate(item.Url, UriKind.Absolute, out var uri) && uri.Scheme == "https" && uri.Port == 443 &&
        uri.UserInfo.Length == 0 && uri.Fragment.Length == 0 && uri.HostNameType == UriHostNameType.Dns &&
        uri.IdnHost == item.Host && item.Host.Contains('.') && !item.Host.EndsWith('.') &&
        !item.Host.EndsWith(".localhost", StringComparison.Ordinal) && !item.Host.EndsWith(".local", StringComparison.Ordinal);

    // Разрешаем только публичные IPv4. Подключение использует проверенный IP, TLS проверяет исходное имя.
    internal static bool Public(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork)
        {
            return false;
        }
        var ip = address.GetAddressBytes();
        return ip[0] is not (0 or 10 or 127 or >= 224) &&
            !(ip[0] == 100 && ip[1] is >= 64 and <= 127) &&
            !(ip[0] == 169 && ip[1] == 254) && !(ip[0] == 172 && ip[1] is >= 16 and <= 31) &&
            !(ip[0] == 192 && ip[1] is 0 or 168 or 88) && !(ip[0] == 198 && ip[1] is 18 or 19 or 51) &&
            !(ip[0] == 203 && ip[1] == 0 && ip[2] == 113) && !address.Equals(IPAddress.Parse("168.63.129.16"));
    }

    internal static SocketsHttpHandler Handler() => new()
    {
        AllowAutoRedirect = false, UseCookies = false, UseProxy = false,
        ConnectCallback = async (context, token) =>
        {
            var endpoint = context.DnsEndPoint;
            if (NewsChannel.Restricted(endpoint.Host))
            {
                throw new HttpRequestException("Автоматический доступ ограничен издателем");
            }
            var addresses = await Dns.GetHostAddressesAsync(endpoint.Host, AddressFamily.InterNetwork, token);
            if (endpoint.Port != 443 || addresses.Length == 0 || !addresses.All(Public))
            {
                throw new HttpRequestException("Недопустимый адрес источника");
            }
            var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                await socket.ConnectAsync(addresses, endpoint.Port, token);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        },
    };
}
