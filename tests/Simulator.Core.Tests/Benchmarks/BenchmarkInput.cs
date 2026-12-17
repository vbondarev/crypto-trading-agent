using System.Security.Cryptography;
using System.Text.Json;
using Simulator.Core.Tests.Fixtures;

namespace Simulator.Core.Tests.Benchmarks;

internal sealed record BenchmarkInput(string Location, string[] RequiredFiles, string Manifest = "manifest.json", bool SourceInventory = false)
{
    public string Directory => Path.IsPathFullyQualified(Location)
        ? Location
        : Environment.GetEnvironmentVariable(Location) is { Length: > 0 } path
            ? Path.GetFullPath(path)
            : throw new FileNotFoundException($"Укажи {Location}.");

    public void Verify()
    {
        var directory = Directory;
        var manifest = ReadJson(Path.Combine(directory, Manifest));
        if (directory == TestFixtures.DirectoryFor("S01")
            ? manifest.GetProperty("scenario").GetString() != "synthetic-series-v1"
            : manifest.GetProperty("referenceCommit").GetString() != TestFixtures.ReferenceCommit)
        {
            throw new InvalidDataException($"Неверный SHA исходного эталона в {directory}.");
        }

        var hashes = manifest.GetProperty("fixtureSha256");
        foreach (var file in RequiredFiles)
        {
            if (!hashes.TryGetProperty(file, out _))
            {
                throw new InvalidDataException($"Для {file} не указан SHA-256 в {directory}.");
            }
        }

        foreach (var item in hashes.EnumerateObject())
        {
            var path = ResolveFile(directory, item.Name);
            using var stream = File.OpenRead(path);
            if (!string.Equals(Convert.ToHexStringLower(SHA256.HashData(stream)), item.Value.GetString(), StringComparison.Ordinal))
            {
                throw new InvalidDataException($"Неверный SHA-256 файла {path}.");
            }
        }

        if (SourceInventory)
        {
            VerifyCombinedSources(manifest.GetProperty("sources").EnumerateObject()
                .Select(source => source.Value.GetProperty("bytes").GetInt64()), directory);
        }

        if (Location == "SIMULATOR_HISTORY_ARCHIVE")
        {
            var sources = ReadJson(Path.Combine(directory, "full-expected.json")).GetProperty("sources");
            VerifyCombinedSources(sources.EnumerateObject().Select(source =>
            {
                if (!hashes.TryGetProperty(source.Name, out _))
                {
                    throw new InvalidDataException($"Для исходного файла {source.Name} не указан SHA-256.");
                }

                return new FileInfo(ResolveFile(directory, source.Name)).Length;
            }), directory);
        }

        if (Location == "SIMULATOR_EXIT_RESEARCH_ARCHIVE" &&
            manifest.GetProperty("sources").EnumerateObject().Count() != 1063)
        {
            throw new InvalidDataException("Не подтверждена опись из 1063 исходных файлов исследования выходов.");
        }

        if (Location == "SIMULATOR_TICK_ARCHIVE")
        {
            var ticks = manifest.GetProperty("tradeArchive");
            var minutes = ticks.GetProperty("minutes");
            if (ticks.GetProperty("bytes").GetInt32() != 13144141 ||
                ticks.GetProperty("sha256").GetString() != "413b92137ad77a657a2f2e7872087721e0cee6fef3ce584d668328c46240edb1" ||
                minutes.EnumerateObject().Count() != 2 ||
                minutes.GetProperty("1796138160000").GetProperty("trades").GetInt32() != 1104 ||
                minutes.GetProperty("1796138400000").GetProperty("trades").GetInt32() != 581)
            {
                throw new InvalidDataException("Не подтверждён архив сделок SOLUSDT для тиковых вариантов.");
            }
        }
    }

    private static void VerifyCombinedSources(IEnumerable<long> sourceSizes, string directory)
    {
        var sizes = sourceSizes.ToArray();
        if (sizes.Length != 14 || sizes.Any(size => size <= 0) || sizes.Sum() != 486510)
        {
            throw new InvalidDataException($"Не подтверждён исходный архив A–C для {directory}.");
        }
    }

    private static string ResolveFile(string directory, string name)
    {
        var path = Path.GetFullPath(name, directory);
        var relative = Path.GetRelativePath(directory, path);
        if (Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            throw new InvalidDataException($"Путь {name} выходит за границы архива.");
        }

        return path;
    }

    public static JsonElement ReadJson(string path)
    {
        using var stream = File.OpenRead(path);
        using var document = JsonDocument.Parse(stream);
        return document.RootElement.Clone();
    }
}
