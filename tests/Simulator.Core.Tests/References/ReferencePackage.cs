using System.Formats.Tar;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Simulator.Core.Tests.Archive;

namespace Simulator.Core.Tests.References;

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
        if (Path.IsPathRooted(name) || name.Contains('\\') || name.Contains(':') || name.Split('/').Any(part =>
            part is "" or "." or ".." || part.EndsWith('.') || part.EndsWith(' ') || part.Any(char.IsControl)))
        {
            throw new InvalidDataException("Недопустимый путь в пакете.");
        }

        var path = Path.GetFullPath(name, root);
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
            throw new InvalidDataException("Неверный SHA-256 пакета.");
        }

        directory = Path.GetFullPath(directory);
        var parent = Path.GetDirectoryName(directory) ?? throw new IOException("Нужен новый каталог.");
        if (Path.Exists(directory) || !Directory.Exists(parent))
        {
            throw new IOException("Для распаковки нужен новый каталог.");
        }

        CheckParents(parent);
        using var tar = TemporaryTar(parent);
        stream.Position = 0;
        ReferenceXz.Transform(stream, tar, decompress: true);
        tar.Position = 0;
        var staging = Path.Combine(parent, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            ReadTar(tar, staging);
            CheckLayout(staging);
            Directory.Move(staging, directory);
        }
        finally
        {
            if (Directory.Exists(staging))
            {
                Directory.Delete(staging, recursive: true);
            }
        }
    }

    private static FileStream TemporaryTar(string parent) =>
        new(Path.Combine(parent, Path.GetRandomFileName()), FileMode.CreateNew, FileAccess.ReadWrite,
            FileShare.None, 81920, FileOptions.DeleteOnClose);

    internal static void CheckParents(string parent)
    {
        for (var dir = new DirectoryInfo(parent); dir != null; dir = dir.Parent)
        {
            if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                throw new IOException("Недопустимая ссылка в пути.");
            }
        }
    }

    internal static void ReadTar(Stream tar, string directory, int maxEntries = 100_000, long remaining = 4L << 30)
    {
        using var reader = new TarReader(tar, leaveOpen: true);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Span<byte> header = stackalloc byte[512];
        while (true)
        {
            if (tar.Length - tar.Position < 1024)
            {
                throw new InvalidDataException("Неполный поток TAR.");
            }

            tar.ReadExactly(header);
            if (!header.ContainsAnyExcept((byte)0))
            {
                tar.ReadExactly(header);
                if (header.ContainsAnyExcept((byte)0) || tar.Position != tar.Length || names.Count == 0)
                {
                    throw new InvalidDataException("Неверное окончание TAR.");
                }

                return;
            }

            // Отклоняем записи расширений до разбора их содержимого классом TarReader.
            if (!ValidChecksum(header) || header[156] != (byte)'0' || !header.Slice(257, 6).SequenceEqual("ustar\0"u8) ||
                header.Slice(157, 100).ContainsAnyExcept((byte)0) || names.Count >= maxEntries)
            {
                throw new InvalidDataException("Ожидается обычный файл USTAR.");
            }

            tar.Position -= header.Length;
            var start = tar.Position;
            var item = reader.GetNextEntry() ?? throw new InvalidDataException("Нет файла TAR.");
            var path = Resolve(directory, item.Name);
            if (item is not UstarTarEntry || item.EntryType != TarEntryType.RegularFile ||
                !names.Add(item.Name) || item.Length < 0 || item.Length > remaining)
            {
                throw new InvalidDataException("Неверный файл, повтор пути или превышение лимита TAR.");
            }

            remaining -= item.Length;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            item.DataStream?.CopyTo(output);
            if (output.Length != item.Length)
            {
                throw new InvalidDataException("Неполный файл TAR.");
            }

            tar.Position = start + 512 + ((item.Length + 511) / 512 * 512);
        }
    }

    private static bool ValidChecksum(ReadOnlySpan<byte> header)
    {
        var expected = 0;
        foreach (byte digit in header.Slice(148, 6))
        {
            if (digit is < (byte)'0' or > (byte)'7')
            {
                return false;
            }

            expected = (expected * 8) + digit - '0';
        }

        var sum = 0;
        for (var i = 0; i < header.Length; i++)
        {
            sum += i is >= 148 and < 156 ? 32 : header[i];
        }

        return expected == sum;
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

    internal static void Pack(string root, string packagePath)
    {
        CheckParents(root);
        var options = new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false, RecurseSubdirectories = true };
        var count = 0;
        var remaining = 4L << 30;
        foreach (var entry in new DirectoryInfo(root).EnumerateFileSystemInfos("*", options))
        {
            if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                throw new InvalidDataException("Ссылка в исходном профиле.");
            }

            if (entry is FileInfo file && (++count > 100_000 || (remaining -= file.Length) < 0))
            {
                throw new InvalidDataException("Превышен лимит TAR.");
            }
        }

        CheckLayout(root);
        var parent = Path.GetDirectoryName(Path.GetFullPath(packagePath))!;
        CheckParents(parent);
        using var tar = TemporaryTar(parent);
        using (var writer = new TarWriter(tar, TarEntryFormat.Ustar, leaveOpen: true))
        {
            foreach (var path in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                .Select(p => Path.GetRelativePath(root, p).Replace('\\', '/')).Order(StringComparer.Ordinal))
            {
                using var input = File.OpenRead(Resolve(root, path));
                writer.WriteEntry(new UstarTarEntry(TarEntryType.RegularFile, path)
                {
                    ModificationTime = DateTimeOffset.UnixEpoch,
                    Mode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
                    DataStream = input,
                });
            }
        }

        tar.Position = 0;
        var temporary = Path.Combine(parent, Path.GetRandomFileName());
        var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (output)
            {
                ReferenceXz.Transform(tar, output, decompress: false);
            }

            File.Move(temporary, packagePath);
        }
        catch
        {
            File.Delete(temporary);
            throw;
        }
    }
}
