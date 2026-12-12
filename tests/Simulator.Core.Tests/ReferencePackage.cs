using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Simulator.Core.Tests;

internal static class ReferencePackage
{
    internal static readonly JsonSerializerOptions Json = new() { AllowDuplicateProperties = false, WriteIndented = true };

    internal static JsonObject Read(string file) =>
        JsonNode.Parse(File.ReadAllBytes(file), documentOptions: new() { AllowDuplicateProperties = false })!.AsObject();

    internal static string Hash(string file)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    internal static string Resolve(string root, string name)
    {
        if (name.Contains('\\') || name.Contains(':') || name.Split('/').Any(part =>
            part is "" or "." or ".." || part.EndsWith('.') || part.EndsWith(' ') || part.Any(char.IsControl)))
        {
            throw new InvalidDataException("Недопустимый путь в пакете.");
        }

        string path = Path.GetFullPath(name, root);
        if (!ArchiveRegistry.IsInside(root, path))
        {
            throw new InvalidDataException("Выход за каталог профиля.");
        }

        return path;
    }

    internal static void Extract(string file, string sha, string directory)
    {
        using var stream = File.OpenRead(file);
        if (Convert.ToHexStringLower(SHA256.HashData(stream)) != sha)
        {
            throw new InvalidDataException("Неверный SHA-256 ZIP.");
        }

        stream.Position = 0;
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long remaining = 4L << 30;
        if (zip.Entries.Count is 0 or > 100_000)
        {
            throw new InvalidDataException("Неверный размер описи.");
        }

        foreach (var item in zip.Entries)
        {
            Resolve(directory, item.FullName);
            if (!names.Add(item.FullName) || (item.ExternalAttributes & 0xF0000000) is not (0 or 0x80000000) ||
                (item.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0 || item.Length > remaining)
            {
                throw new InvalidDataException("Ссылка, повтор пути или превышение лимита ZIP.");
            }

            remaining -= item.Length;
        }

        if (Directory.Exists(directory))
        {
            throw new IOException("Для распаковки нужен новый каталог.");
        }

        foreach (var item in zip.Entries)
        {
            var path = Resolve(directory, item.FullName);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            item.ExtractToFile(path);
        }
    }

    internal static void CheckLayout(string root)
    {
        var registry = Read(Path.Combine(root, "registry.json"));
        var environment = Read(Path.Combine(root, "archives.json"));
        if (!JsonNode.DeepEquals(registry["environment"], environment))
        {
            throw new InvalidDataException("Настройки профиля не совпадают.");
        }

        foreach (var pair in environment)
        {
            Resolve(root, pair.Value!.GetValue<string>());
        }

        var expected = new HashSet<string>(StringComparer.Ordinal) { "registry.json", "archives.json" };
        foreach (var (file, metadata) in registry["files"]!.AsObject())
        {
            var path = Resolve(root, file);
            if (!file.StartsWith("data/", StringComparison.Ordinal) || !expected.Add(file) ||
                Hash(path) != metadata!["sha256"]!.GetValue<string>())
            {
                throw new InvalidDataException($"Файл не прошёл проверку: {file}");
            }
        }

        foreach (var group in registry["groups"]!.AsObject())
        {
            Resolve(root, group.Key);
            foreach (var member in group.Value!.AsArray())
            {
                var name = member!.GetValue<string>();
                Resolve(root, name);
                if (!expected.Contains(name))
                {
                    throw new InvalidDataException("Потеряна связь группы с входом.");
                }
            }
        }

        if (!expected.SetEquals(Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))))
        {
            throw new InvalidDataException("Лишние файлы в профиле.");
        }
    }

    internal static void Pack(string root, string zipPath)
    {
        CheckLayout(root);
        using var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        foreach (var path in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            var entry = zip.CreateEntry(Path.GetRelativePath(root, path).Replace('\\', '/'), CompressionLevel.Fastest);
            entry.LastWriteTime = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
            using var input = File.OpenRead(path);
            using var output = entry.Open();
            input.CopyTo(output);
        }
    }
}
