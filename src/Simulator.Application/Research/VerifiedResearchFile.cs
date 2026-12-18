using System.Security.Cryptography;

namespace Simulator.Application.Research;

public sealed record VerifiedResearchFile(string Path, string Sha256)
{
    internal byte[] Read()
    {
        var bytes = File.ReadAllBytes(Path);
        if (!string.Equals(Convert.ToHexStringLower(SHA256.HashData(bytes)), Sha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"{Path}: SHA-256 mismatch.");
        }

        return bytes;
    }
}
