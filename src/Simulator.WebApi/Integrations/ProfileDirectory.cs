using System.Collections.Concurrent;

namespace Simulator.WebApi.Integrations;

internal sealed class ProfileDirectory : IAsyncDisposable
{
    private readonly ConcurrentDictionary<Guid, CodexProfile> profiles = new();
    public CodexProfile? Find(Guid key) => profiles.GetValueOrDefault(key);

    private static string DirectoryFor(Guid key) => Path.Combine(
        Environment.GetEnvironmentVariable("CODEX_HOME") ?? throw new InvalidOperationException(), "profiles", key.ToString("N"));

    // Только внутренняя привязка WebApi, пока её сессия действительна.
    public async Task<CodexProfile?> Restore(Guid key, string owner, CancellationToken token)
    {
        if (Find(key) is { } existing)
        {
            return existing;
        }

        var path = DirectoryFor(key);
        var marker = Path.Combine(path, "confirmed");
        if (!File.Exists(marker) || !File.Exists(Path.Combine(path, "auth.json")) ||
            await File.ReadAllTextAsync(marker, token) != owner)
        {
            return null;
        }

        var profile = new CodexProfile(path);
        try
        {
            await profile.Client.InitializeAsync(token);
            if (File.Exists(marker) && profiles.TryAdd(key, profile))
            {
                return profile;
            }
        }
        finally
        {
            if (Find(key) != profile)
            {
                await profile.DisposeAsync();
            }
        }

        return Find(key);
    }

    public async Task<IResult> Exchange(Guid key, string action, CancellationToken token = default)
    {
        if (Environment.GetEnvironmentVariable("CODEX_SIMULATION") == "1")
        {
            // Отдельное пространство синтетических владельцев без доступа к реальным ключам.
            return action switch
            {
                "begin" => Results.Ok(new LoginState(Url: "about:blank", Code: "TEST")),
                "poll" => Results.Ok(new LoginState(Owner: File.Exists("/tmp/scenario") &&
                    (await File.ReadAllTextAsync("/tmp/scenario", token)).Trim() == "other-owner" ? "fixture:other" : "fixture:ci")),
                _ => Results.NoContent(),
            };
        }

        try
        {
            if (action == "begin")
            {
                var path = DirectoryFor(key);
                if (OperatingSystem.IsWindows())
                {
                    return Results.StatusCode(503);
                }

                if (Directory.Exists(path))
                {
                    return Results.Conflict();
                }

                Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                var profile = new CodexProfile(path);
                if (!profiles.TryAdd(key, profile))
                {
                    await profile.DisposeAsync();
                    return Results.Conflict();
                }

                return Results.Ok(await profile.Begin(token));
            }

            if (action == "poll" && Find(key) is { } current && await current.Poll() is { } result)
            {
                await File.WriteAllTextAsync(Path.Combine(current.Home, "confirmed"), result.Owner, token);
                return Results.Ok(result);
            }
        }
        catch (Exception)
        {
            // Ошибки поставщика могут содержать сведения для входа.
        }

        var marker = Path.Combine(DirectoryFor(key), "confirmed");
        if (File.Exists(marker))
        {
            File.Delete(marker);
        }

        if (profiles.TryRemove(key, out var old))
        {
            await old.SignOut();
        }

        return action == "end" ? Results.NoContent() : Results.Unauthorized();
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var profile in profiles.Values)
        {
            await profile.DisposeAsync();
        }
    }
}
