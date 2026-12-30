using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Https;

namespace Simulator.Hosting.Integrations;

// Отдельная пара сертификатов для каждого развёртывания. Без пары частный путь закрыт.
internal static class ObservationChannel
{
    private const string Root = "/run/secrets/comparison";
    private const int Port = 8443;

    internal static bool Matches(X509Certificate2? certificate, string pin, DateTime now) =>
        certificate != null && certificate.NotBefore.ToUniversalTime() <= now && now < certificate.NotAfter.ToUniversalTime() &&
        certificate.GetCertHashString(HashAlgorithmName.SHA256) == pin;

    private static bool Trusted(X509Certificate2? certificate) =>
        Matches(certificate, File.ReadAllText(Path.Combine(Root, "peer.sha256")).Trim(), DateTime.UtcNow);

    private static X509Certificate2 Certificate() =>
        X509Certificate2.CreateFromPemFile(Path.Combine(Root, "local.crt"), Path.Combine(Root, "local.key"));

    internal static void Listen(IWebHostBuilder host)
    {
        if (!Directory.Exists(Root))
        {
            return;
        }
        host.ConfigureKestrel(server =>
        {
            server.ListenAnyIP(8080);
            server.ListenAnyIP(Port, listener => listener.UseHttps(https =>
            {
                https.ServerCertificate = Certificate();
                https.ClientCertificateMode = ClientCertificateMode.RequireCertificate;
                https.ClientCertificateValidation = (cert, _, _) => Trusted(cert);
            }));
        });
    }

    internal static bool Authorized(Microsoft.AspNetCore.Http.HttpContext context) =>
        context.Connection.LocalPort == Port && context.Request.IsHttps && Trusted(context.Connection.ClientCertificate);

    internal static HttpClient Create()
    {
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = false, UseCookies = false, UseProxy = false,
            ServerCertificateCustomValidationCallback = (_, cert, _, errors) =>
                (errors & (SslPolicyErrors.RemoteCertificateNameMismatch | SslPolicyErrors.RemoteCertificateNotAvailable)) == 0 &&
                Trusted(cert),
        };
        handler.ClientCertificates.Add(Certificate());
        return new(handler) { BaseAddress = new Uri($"https://coordinator:{Port}/") };
    }
}
