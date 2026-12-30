using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Simulator.WebApi.Integrations;

// Защищённое операторское сопоставление. Не искать другой профиль при отзыве.
internal sealed class VelesAccess(BrowserSessions sessions, string root = "/run/secrets/veles")
{
    internal sealed class Binding
    {
        public required Guid Profile { get; init; }
        public required string Owner { get; init; }
        public required string Subject { get; init; }
        public required Uri Endpoint { get; init; }
        public required string Revision { get; init; }
        public required string CredentialHash { get; init; }
        public required DateTimeOffset Expires { get; init; }
        public required string[] Permissions { get; init; }

        internal string Identity => StrategySearch.Digest(new { Profile, Owner, Subject, Endpoint, Revision, CredentialHash, Expires, Permissions });
    }

    internal async Task<(Binding Proof, string Credential)> Resolve(string owner, Guid profile, CancellationToken token)
    {
        if (sessions.Profile(owner, profile) != profile)
        {
            throw new UnauthorizedAccessException();
        }
        var directory = Path.Combine(root, profile.ToString("N"));
        var proof = JsonSerializer.Deserialize<Binding>(await File.ReadAllBytesAsync(Path.Combine(directory, "binding.json"), token))
            ?? throw new InvalidDataException();
        var credential = (await File.ReadAllTextAsync(Path.Combine(directory, "access"), token)).Trim();
        if (proof.Profile != profile || proof.Owner != owner || string.IsNullOrWhiteSpace(proof.Subject) ||
            string.IsNullOrWhiteSpace(proof.Revision) || proof.Expires <= DateTimeOffset.UtcNow ||
            proof.Endpoint is not { IsAbsoluteUri: true, Scheme: "https", UserInfo: "", Query: "", Fragment: "" } ||
            proof.Permissions == null || string.IsNullOrWhiteSpace(credential) ||
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(credential))) != proof.CredentialHash)
        {
            throw new UnauthorizedAccessException();
        }
        return (proof, credential);
    }
}
