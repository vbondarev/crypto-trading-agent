using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Simulator.Core.Replay;

namespace Simulator.Core.Tests.References;

internal sealed class ReferenceStore(bool publish = false)
{
    internal const string Repository = "vbondarev/crypto-trading-agent-references";
    private const string Remote = "github.com/" + Repository;

    internal static void ValidatePin(string tag, string hash)
    {
        if (!Regex.IsMatch(tag, @"\Av[0-9][A-Za-z0-9.-]{0,62}\z") || tag.Contains("..", StringComparison.Ordinal) ||
            tag.EndsWith('.') || !Regex.IsMatch(hash, @"\A[a-f0-9]{64}\z"))
        {
            throw new InvalidDataException("Проверь версию и SHA-256.");
        }
    }

    internal static string Asset(string tag) => $"simulator-reference-{tag}.tar.xz";

    internal async Task DownloadAsync(string tag, string hash, string output, bool draft = false)
    {
        ValidatePin(tag, hash);
        await CheckRemoteAsync(false);
        var release = await GhAsync("release", "view", tag, "--repo", Remote, "--json", "tagName,isDraft,assets");
        ValidateRelease(release, tag, draft);
        await GhAsync("release", "download", tag, "--repo", Remote, "--pattern", Asset(tag), "--output", output);
        if (ReferencePackage.Hash(output) != hash)
        {
            throw new InvalidDataException("Подмена пакета выпуска.");
        }
    }

    internal async Task PublishAsync(string tag, string sha, string package, string work)
    {
        RequirePublisher();
        ValidatePin(tag, sha);
        var stage = Path.Combine(work, Asset(tag));
        File.Copy(package, stage);
        if (ReferencePackage.Hash(stage) != sha)
        {
            throw new InvalidDataException("Пакет изменён после проверки.");
        }

        await CheckRemoteAsync(true);
        await GhAsync("release", "create", tag, "--repo", Remote, "--draft", "--title", tag, "--notes", "SHA-256 " + sha, stage);
        await DownloadAsync(tag, sha, Path.Combine(work, "draft.tar.xz"), draft: true);
        await CheckRemoteAsync(true);
        await GhAsync("release", "edit", tag, "--repo", Remote, "--draft=false", "--latest");
    }

    private void RequirePublisher()
    {
        if (!publish)
        {
            throw new UnauthorizedAccessException("Режим чтения.");
        }
    }

    internal static void ValidateRelease(string release, string tag, bool draft)
    {
        using var document = JsonDocument.Parse(release);
        var root = document.RootElement;
        if (root.GetProperty("isDraft").GetBoolean() != draft || root.GetProperty("tagName").GetString() != tag)
        {
            throw new InvalidDataException("Версия или статус выпуска не совпадает.");
        }

        var assets = root.GetProperty("assets");
        if (!assets.EnumerateArray().Any(asset => asset.GetProperty("name").GetString() == Asset(tag)))
        {
            throw new FileNotFoundException("В выпуске отсутствует закреплённый TAR + XZ.");
        }

        if (assets.GetArrayLength() != 1)
        {
            throw new InvalidDataException("Лишний файл выпуска.");
        }
    }

    internal static void ValidateAccess(string json, bool writing)
    {
        using var doc = JsonDocument.Parse(json);
        var repo = doc.RootElement;
        if (repo.GetProperty("id").GetInt64() != 1493948866 ||
            repo.GetProperty("full_name").GetString() != Repository || repo.GetProperty("visibility").GetString() != "private" ||
            repo.GetProperty("fork").GetBoolean() || !repo.GetProperty("permissions").GetProperty(writing ? "push" : "pull").GetBoolean())
        {
            throw new UnauthorizedAccessException("Проверь приватность, владельца и доступ.");
        }
    }

    private static async Task CheckRemoteAsync(bool writing)
    {
        ValidateAccess(await GhAsync("api", "--hostname", "github.com", "repos/" + Repository), writing);
        if (writing)
        {
            var users = await GhAsync("api", "--hostname", "github.com", "repos/" + Repository + "/collaborators?per_page=2");
            using var access = JsonDocument.Parse(users);
            if (access.RootElement.GetArrayLength() != 1 || access.RootElement[0].GetProperty("login").GetString() != "vbondarev")
            {
                throw new UnauthorizedAccessException("Изменился состав участников.");
            }
        }
    }

    internal static IOException Failure(string command, string operation, string message)
    {
        if (command == "release" && operation is "view" or "download" &&
            message.Trim() is "release not found" or "no assets match the file pattern" or "no assets to download")
        {
            return new FileNotFoundException("Закреплённый выпуск или TAR + XZ отсутствует.");
        }

        return new IOException($"GitHub: операция {command} {operation} не выполнена. Проверь доступ, сеть и состояние выпуска.");
    }

    private static async Task<string> GhAsync(params string[] args)
    {
        var start = new ProcessStartInfo("gh")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.Environment["GH_PROMPT_DISABLED"] = "1";
        start.Environment["GH_HOST"] = "github.com";
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        using var process = Process.Start(start) ?? throw new IOException("Не удалось запустить gh.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        await Task.WhenAll(output, error);
        if (process.ExitCode != 0)
        {
            throw Failure(args[0], args[1], await error);
        }

        return await output;
    }
}
