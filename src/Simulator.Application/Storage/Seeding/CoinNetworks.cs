namespace Simulator.Application.Storage.Seeding;

internal static class CoinNetworks
{
    internal static bool Valid(IReadOnlyDictionary<string, string?> networks) =>
        networks.All(x => Valid(x.Key, x.Value));

    internal static bool Valid(string key, string? address) =>
        key.Length > 0 && char.IsAsciiLetterLower(key[0]) &&
        key.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-') &&
        (address == null || address.Length > 0 && !address.Any(c => char.IsControl(c) || char.IsWhiteSpace(c)));
}
