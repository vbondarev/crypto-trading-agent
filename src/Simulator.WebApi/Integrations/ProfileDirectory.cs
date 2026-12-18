using System.Collections.Concurrent;

namespace Simulator.WebApi.Integrations;

internal sealed class ProfileDirectory : IAsyncDisposable
{
    private readonly ConcurrentDictionary<Guid, CodexProfile> profiles = new();
    public CodexProfile? Find(Guid key) => profiles.GetValueOrDefault(key);

    public async Task<IResult> Exchange(Guid key, string action)
    {
        if (Environment.GetEnvironmentVariable("CODEX_SIMULATION") == "1")
        {
            // Отдельное пространство синтетических владельцев без доступа к реальным ключам.
            return action switch
            {
                "begin" => Results.Ok(new LoginState(Url: "about:blank", Code: "TEST")),
                "poll" => Results.Ok(new LoginState(Owner: File.Exists("/tmp/scenario") &&
                    File.ReadAllText("/tmp/scenario").Trim() == "other-owner" ? "fixture:other" : "fixture:ci")),
                _ => Results.NoContent(),
            };
        }

        try
        {
            if (action == "begin")
            {
                var parent = Environment.GetEnvironmentVariable("CODEX_HOME") ?? throw new InvalidOperationException();
                var path = Path.Combine(parent, "profiles", Guid.NewGuid().ToString("N"));
                if (OperatingSystem.IsWindows())
                {
                    return Results.StatusCode(503);
                }

                Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                var profile = new CodexProfile(path);
                if (!profiles.TryAdd(key, profile))
                {
                    await profile.DisposeAsync();
                    return Results.Conflict();
                }

                return Results.Ok(await profile.Begin());
            }

            if (action == "poll" && Find(key) is { } current && await current.Poll() is { } result)
            {
                return Results.Ok(result);
            }
        }
        catch (Exception)
        {
            // Ошибки поставщика могут содержать сведения для входа.
        }

        if (profiles.TryRemove(key, out var old))
        {
            await old.DisposeAsync();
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
