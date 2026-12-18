using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using Xunit;

namespace Simulator.Core.Tests.Fixtures;

internal static class TestFixtures
{
    internal const string ReferenceCommit = "0025a5d81e891234b09cf956e1665345ade254c2";
    private static readonly ConcurrentDictionary<(string Directory, string File), Lazy<JsonElement>> verified = new();
    private static readonly ConcurrentDictionary<(string Directory, string File, string Id, bool Nested),
        Lazy<Dictionary<string, JsonElement>>> cases = new();

    internal static string DirectoryFor(string stage) => Path.Combine(AppContext.BaseDirectory, "Fixtures", stage);

    internal static JsonElement Read(string directory, string file) =>
        verified.GetOrAdd((directory, file), static key => new(() => ReadVerified(key.Directory, key.File))).Value;

    internal static JsonElement ReadVerified(string directory, string file)
    {
        using var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(directory, "manifest.json")));
        if (directory == DirectoryFor("Landing"))
        {
            Assert.Equal("synthetic-grid-v1", manifest.RootElement.GetProperty("scenario").GetString());
        }
        else
        {
            Assert.Equal(ReferenceCommit, manifest.RootElement.GetProperty("referenceCommit").GetString());
        }

        var expected = manifest.RootElement.GetProperty("fixtureSha256").GetProperty(file).GetString();
        var bytes = File.ReadAllBytes(Path.Combine(directory, file));
        Assert.True(expected == Convert.ToHexStringLower(SHA256.HashData(bytes)), $"{file}: SHA-256 mismatch");
        using var doc = JsonDocument.Parse(bytes);
        return doc.RootElement.Clone();
    }

    // При обнаружении читаются только имена. Каждый тест проверяет закреплённый артефакт до разбора сценария.
    internal static TheoryData<string> Names(string directory, string file = "small.json", string id = "name", bool nested = false)
    {
        using var doc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(directory, file)));
        var names = new TheoryData<string>();
        foreach (var row in doc.RootElement.EnumerateArray())
        {
            names.Add(Name(row, id, nested));
        }

        return names;
    }

    internal static JsonElement Case(string directory, string name, string file = "small.json", string id = "name", bool nested = false) =>
        cases.GetOrAdd((directory, file, id, nested), static key => new(() =>
            Read(key.Directory, key.File).EnumerateArray()
                .ToDictionary(row => Name(row, key.Id, key.Nested), StringComparer.Ordinal))).Value[name];

    private static string Name(JsonElement row, string id, bool nested) =>
        (nested ? row.GetProperty("input") : row).GetProperty(id).GetString()!;
}
