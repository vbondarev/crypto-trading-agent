using System.Text.Json;
using Simulator.Core.Tests.Archive;

namespace Simulator.Core.Tests.References;

internal static class ReferenceCommands
{
    internal const string Version = "v1.0";
    internal const string Sha256 = "8a2046f9fee460bd358ef98f5b6947d50813cb959cda7d112ebd2e7345e3eb04";

    public static async Task<int> RunAsync(string[] args)
    {
        try
        {
            switch (args)
            {
                case ["fetch", var destination]:
                    var work = NewDirectory(destination);
                    var package = Path.Combine(work, ReferenceStore.Asset(Version));
                    await new ReferenceStore().DownloadAsync(Version, Sha256, package);
                    return await VerifyAsync(package, Sha256, work);
                case ["check", var local, var output]:
                    return await VerifyAsync(Path.GetFullPath(local), Sha256, NewDirectory(output));
                case ["prepare", var original, var edit, var target]:
                    ReferenceEdit.Prepare(Path.GetFullPath(original), Path.GetFullPath(edit), NewDirectory(target), Sha256);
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
                    Console.WriteLine("--references fetch NEW_DIR | check PACKAGE NEW_DIR | prepare BASE_PACKAGE CHANGE_JSON NEW_DIR | publish PACKAGE NEW_DIR --approve VERSION@SHA256");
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
        Console.WriteLine($"Версия {Version}, SHA-256 TAR + XZ и файлов совпадают.");
        return await SimulatorArchive.RunAsync(["--profile", root, "--out", Path.Combine(work, "reports")]);
    }
}
