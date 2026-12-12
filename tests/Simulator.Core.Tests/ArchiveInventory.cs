using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Simulator.Core.Tests;

internal static class ArchiveInventory
{
    private const string ApprovedSha256 = "da036f83d199c092c1936afca7a399034815fb20453deb1e113fe10094d8e4d4";

    public static void Verify(IReadOnlyDictionary<ArchiveCaseId, string[]> cases,
        IReadOnlyDictionary<string, string[]> groups, IReadOnlyDictionary<string, JsonElement> files,
        IReadOnlyDictionary<string, string> environment)
    {
        var roots = environment.OrderByDescending(item => item.Value.Length)
            .ThenBy(item => item.Key, StringComparer.Ordinal).ToArray();
        var rows = new List<string>();
        foreach (var (id, groupNames) in cases)
        {
            foreach (var group in groupNames)
            {
                rows.Add(JsonSerializer.Serialize(new[] { "case", id.Test, id.Variant, group }));
            }
        }

        foreach (var (group, paths) in groups)
        {
            foreach (var path in paths)
            {
                var sha = files[path].GetProperty("sha256").GetString()!.ToLowerInvariant();
                rows.Add(JsonSerializer.Serialize(new[] { "file", group, LogicalPath(path, roots), sha }));
            }
        }

        rows.Sort(StringComparer.Ordinal);
        var actual = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', rows))));
        if (actual != ApprovedSha256)
        {
            throw new InvalidDataException($"Опись архивного профиля отличается от утверждённой. SHA-256 описи: {actual}.");
        }
    }

    // The fingerprint survives moving roots. External files are still bound by group, leaf name and content.
    private static string LogicalPath(string path, KeyValuePair<string, string>[] roots)
    {
        foreach (var (key, root) in roots)
        {
            if (ArchiveRegistry.IsInside(root, path))
            {
                return key + "/" + Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/');
            }
        }

        return "external/" + Path.GetFileName(path);
    }
}
