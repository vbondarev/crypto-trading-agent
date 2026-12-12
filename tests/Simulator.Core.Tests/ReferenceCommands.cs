using System.Text.Json;

namespace Simulator.Core.Tests;

internal static class ReferenceCommands
{
    internal const string Version = "v1-rc1";
    internal const string Sha256 = "fc3c83add7f760d6c2de4f17d2ce06860e08306fa90e18ebc30b567b4cd09e6d";

    public static async Task<int> RunAsync(string[] args)
    {
        try
        {
            switch (args)
            {
                case ["fetch", var destination]:
                    var work = NewDirectory(destination);
                    var zip = Path.Combine(work, ReferenceStore.Asset(Version));
                    await new ReferenceStore().DownloadAsync(Version, Sha256, zip);
                    return await VerifyAsync(zip, Sha256, work);
                case ["check", var local, var output]:
                    return await VerifyAsync(Path.GetFullPath(local), Sha256, NewDirectory(output));
                case ["prepare", var original, var edit, var target]:
                    ReferenceEdit.Prepare(Path.GetFullPath(original), Path.GetFullPath(edit), NewDirectory(target));
                    return 0;
                case ["publish", var archive, var folder, "--approve", var confirmation]:
                    if (confirmation != Version + "@" + Sha256)
                    {
                        throw new UnauthorizedAccessException("Нужно подтверждение конкретной версии и SHA-256.");
                    }

                    var staging = NewDirectory(folder);
                    var source = Path.GetFullPath(archive);
                    if (await VerifyAsync(source, Sha256, staging) != 0)
                    {
                        return 1;
                    }

                    await new ReferenceStore(publish: true).PublishAsync(Version, Sha256, source, staging);
                    Console.WriteLine("Выпуск создан. Выполни fetch из чистого каталога перед переключением.");
                    return 0;
                default:
                    Console.WriteLine("--references fetch NEW_DIR | check ZIP NEW_DIR | prepare BASE_ZIP CHANGE_JSON NEW_DIR | publish ZIP NEW_DIR --approve VERSION@SHA256");
                    return args is ["--help"] ? 0 : 2;
            }
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or
            ArgumentException or JsonException or InvalidOperationException or KeyNotFoundException or
            System.ComponentModel.Win32Exception or FormatException or NullReferenceException)
        {
            var status = error is FileNotFoundException or DirectoryNotFoundException ? "NEEDS_DATA" : "UNVERIFIED";
            Console.Error.WriteLine($"{status}: {error.Message}");
            return 1;
        }
    }

    private static string NewDirectory(string path)
    {
        if (!File.Exists("Simulator.slnx") || !File.Exists("tests/Simulator.Core.Tests/Simulator.Core.Tests.csproj"))
        {
            throw new InvalidOperationException("Запусти команду из корня проекта.");
        }

        var full = Path.GetFullPath(path);
        var repository = Directory.GetCurrentDirectory();
        if (ArchiveRegistry.IsInside(repository, full) || Path.GetRelativePath(repository, full) == "." ||
            (Directory.Exists(full) && Directory.EnumerateFileSystemEntries(full).Any()))
        {
            throw new IOException("Нужен новый или пустой каталог вне репозитория.");
        }

        for (var parent = new DirectoryInfo(full); parent != null; parent = parent.Parent)
        {
            if (parent.Exists && (parent.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
                Directory.Exists(Path.Combine(parent.FullName, ".git")) || File.Exists(Path.Combine(parent.FullName, ".git"))))
            {
                throw new IOException("Выбери каталог вне Git без ссылок в пути.");
            }
        }

        return Directory.CreateDirectory(full).FullName;
    }

    private static async Task<int> VerifyAsync(string file, string sha, string work)
    {
        var root = Path.Combine(work, "profile");
        ReferencePackage.Extract(file, sha, root);
        ReferencePackage.CheckLayout(root);
        Console.WriteLine($"Версия {Version}, SHA-256 ZIP и файлов совпадают.");
        return await SimulatorArchive.RunAsync(["--profile", root, "--out", Path.Combine(work, "reports")]);
    }
}
