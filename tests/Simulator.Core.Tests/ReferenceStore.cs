using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Simulator.Core.Tests;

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

    internal static string Asset(string tag) => $"simulator-reference-{tag}.zip";

    internal async Task DownloadAsync(string tag, string hash, string output, bool draft = false)
    {
        ValidatePin(tag, hash);
        await CheckRemoteAsync(false);
        var release = await GhAsync("release", "view", tag, "--repo", Remote, "--json", "tagName,isDraft,assets");
        using var document = JsonDocument.Parse(release);
        var root = document.RootElement;
        var name = Asset(tag);
        if (root.GetProperty("isDraft").GetBoolean() != draft || root.GetProperty("tagName").GetString() != tag ||
            root.GetProperty("assets").GetArrayLength() != 1 ||
            root.GetProperty("assets")[0].GetProperty("name").GetString() != name)
        {
            throw new InvalidDataException("Версия или состав выпуска не совпадает.");
        }

        await GhAsync("release", "download", tag, "--repo", Remote, "--pattern", name, "--output", output);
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
        await DownloadAsync(tag, sha, Path.Combine(work, "draft.zip"), draft: true);
        await CheckRemoteAsync(true);
        await GhAsync("release", "edit", tag, "--repo", Remote, "--draft=false", "--latest=false");
    }

    private void RequirePublisher()
    {
        if (!publish)
        {
            throw new UnauthorizedAccessException("Режим чтения.");
        }
    }

    private static async Task CheckRemoteAsync(bool writing)
    {
        var json = await GhAsync("api", "--hostname", "github.com", "repos/" + Repository);
        using var doc = JsonDocument.Parse(json);
        var repo = doc.RootElement;
        if (repo.GetProperty("id").GetInt64() != 1493948866 ||
            repo.GetProperty("full_name").GetString() != Repository || repo.GetProperty("visibility").GetString() != "private" ||
            repo.GetProperty("fork").GetBoolean() || (writing && !repo.GetProperty("permissions").GetProperty("push").GetBoolean()))
        {
            throw new UnauthorizedAccessException("Проверь приватность, владельца и доступ.");
        }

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
            throw new IOException($"GitHub: операция {args[0]} {args[1]} не выполнена. Проверь доступ, сеть и состояние выпуска.");
        }

        return await output;
    }
}
