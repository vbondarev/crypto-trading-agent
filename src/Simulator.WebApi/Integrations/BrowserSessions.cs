using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace Simulator.WebApi.Integrations;

internal sealed class BrowserSessions(IHttpClientFactory clients)
{
    private readonly ConcurrentDictionary<string, BrowserSession> sessions = new();

    private static string Name(HttpContext context) => "research-" + context.Request.Host.Port;

    private static string Confirmation(HttpContext context, Guid attempt) => $"{Name(context)}-{attempt:N}";

    public BrowserSession? Read(HttpContext context) =>
        context.Request.Cookies[Name(context)] is { } key && sessions.TryGetValue(key, out var session) &&
        session.Valid && session.Owner != null && session.Proof != null &&
        context.Request.Cookies[Confirmation(context, session.Attempt)] == session.Proof ? session : null;

    internal HashSet<string> Owners() => sessions.Values.Where(s => s.Valid)
        .Select(s => s.Owner).OfType<string>().ToHashSet(StringComparer.Ordinal);

    internal string[] Groups(string owner) => sessions.Values.Where(s => s.Valid && s.Owner == owner)
        .Select(s => s.Profile.ToString("N")).ToArray();

    internal Guid? Profile(string owner, Guid preferred) =>
        sessions.Values.Where(s => s.Valid && s.Owner == owner).OrderByDescending(s => s.Profile == preferred)
            .Select(s => (Guid?)s.Profile).FirstOrDefault();

    internal async Task Revoke(Guid profile)
    {
        foreach (var session in sessions.Values.Where(s => s.Profile == profile))
        {
            await session.Revocation.CancelAsync();
        }
    }

    private bool Issue(HttpContext context, Guid profile, Guid attempt, string? owner, string? pendingKey = null, BrowserSession? pending = null)
    {
        var secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var key = pendingKey ?? secret;
        var expiry = DateTimeOffset.UtcNow.AddMinutes(owner == null ? 15 : 720);
        var session = new BrowserSession(profile, attempt, owner == null ? null : secret, owner, expiry);
        if (!(pending == null ? sessions.TryAdd(key, session) : sessions.TryUpdate(key, session, pending)))
        {
            return false;
        }
        session.Revocation.CancelAfter(expiry - DateTimeOffset.UtcNow);
        session.Revocation.Token.Register(() =>
        {
            if (sessions.TryRemove(new KeyValuePair<string, BrowserSession>(key, session)))
            {
                _ = End(profile);
            }
        });
        // Только begin меняет указатель попытки. Задержавшийся poll пишет доказательство
        // под собственным именем, не заменяя ни указатель, ни подтверждение нового входа.
        var name = owner == null ? Name(context) : Confirmation(context, attempt);
        context.Response.Cookies.Append(name, secret, new CookieOptions
        {
            HttpOnly = true, Secure = context.Request.IsHttps, SameSite = SameSiteMode.Strict, Path = "/", Expires = expiry.AddMinutes(owner == null ? 720 : 0),
        });
        return true;
    }

    private async Task End(Guid profile)
    {
        try
        {
            using var client = clients.CreateClient("coordinator");
            // Отзыв профиля должен завершиться и при разрыве соединения браузера.
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var response = await client.PostAsJsonAsync("profiles/end", new ProfileKey(profile), timeout.Token);
        }
        catch (HttpRequestException) { }
        catch (OperationCanceledException) { }
    }

    public async Task<IResult> Exchange(HttpContext context, string action)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (context.Request.Headers["X-Research-Auth"] != "1" ||
            context.Request.Headers.Origin != $"{context.Request.Scheme}://{context.Request.Host}")
        {
            return Results.NotFound();
        }

        var key = context.Request.Cookies[Name(context)] ?? "";
        var previous = sessions.GetValueOrDefault(key);
        if (action == "status")
        {
            var viewer = Read(context);
            return Results.Ok(new { connected = viewer != null, attempt = viewer?.Attempt });
        }

        // Другая вкладка могла сменить общую сессию. Попытка сама по себе не даёт доступа.
        if (action is "poll" or "end" &&
            (!Guid.TryParse(context.Request.Headers["X-Research-Attempt"], out var expected) ||
             previous == null || previous.Attempt != expected))
        {
            return Results.Conflict();
        }

        if (action == "end")
        {
            await previous!.Revocation.CancelAsync();
            context.Response.Cookies.Delete(Confirmation(context, previous.Attempt));
            return Results.NoContent();
        }

        if (action is not ("begin" or "poll") ||
            (action == "poll" && previous is not { Owner: null, Valid: true }))
        {
            return Results.NotFound();
        }

        var profile = action == "begin" ? Guid.NewGuid() : previous!.Profile;
        if (action == "begin")
        {
            if (previous != null)
            {
                await previous.Revocation.CancelAsync();
            }
        }

        using var client = clients.CreateClient("coordinator");
        using var response = await client.PostAsJsonAsync("profiles/" + action, new ProfileKey(profile), context.RequestAborted);
        if (!response.IsSuccessStatusCode || await response.Content.ReadFromJsonAsync<LoginState>(context.RequestAborted) is not { } state)
        {
            return Results.Unauthorized();
        }

        if (action == "begin")
        {
            var attempt = Guid.NewGuid();
            if (!Issue(context, profile, attempt, null))
            {
                return Results.Conflict();
            }
            return Results.Ok(new { state.Url, state.Code, attempt });
        }

        if (state.Owner == null)
        {
            return Results.Accepted();
        }

        if (state.Owner.StartsWith("fixture:", StringComparison.Ordinal) &&
            Environment.GetEnvironmentVariable("CODEX_SIMULATION") != "1")
        {
            return Results.Unauthorized();
        }

        if (previous == null || !previous.Valid || !Issue(context, profile, previous.Attempt, state.Owner, key, previous))
        {
            return Results.Unauthorized();
        }

        await previous.Revocation.CancelAsync();
        return Results.Ok(new { connected = true, attempt = previous.Attempt });
    }
}
