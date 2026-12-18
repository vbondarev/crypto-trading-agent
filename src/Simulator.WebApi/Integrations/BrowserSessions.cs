using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace Simulator.WebApi.Integrations;

internal sealed class BrowserSessions(IHttpClientFactory clients)
{
    private readonly ConcurrentDictionary<string, BrowserSession> sessions = new();

    private static string Name(HttpContext context) => "research-" + context.Request.Host.Port;

    public BrowserSession? Read(HttpContext context) =>
        context.Request.Cookies[Name(context)] is { } key && sessions.TryGetValue(key, out var session) &&
        session.Valid && session.Owner != null ? session : null;

    internal string[] Groups(string owner) => sessions.Values.Where(s => s.Valid && s.Owner == owner)
        .Select(s => s.Profile.ToString("N")).ToArray();

    internal Guid? Profile(string owner, Guid preferred) =>
        sessions.Values.Where(s => s.Valid && s.Owner == owner).OrderByDescending(s => s.Profile == preferred)
            .Select(s => (Guid?)s.Profile).FirstOrDefault();

    internal void Revoke(Guid profile)
    {
        foreach (var session in sessions.Values.Where(s => s.Profile == profile))
        {
            session.Revocation.Cancel();
        }
    }

    private void Issue(HttpContext context, Guid profile, Guid attempt, string? owner)
    {
        var key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var expiry = DateTimeOffset.UtcNow.AddMinutes(owner == null ? 15 : 720);
        var session = new BrowserSession(profile, attempt, owner, expiry);
        sessions[key] = session;
        session.Revocation.CancelAfter(expiry - DateTimeOffset.UtcNow);
        session.Revocation.Token.Register(() =>
        {
            if (sessions.TryRemove(key, out _))
            {
                _ = End(profile);
            }
        });
        context.Response.Cookies.Append(Name(context), key, new CookieOptions
        {
            HttpOnly = true, Secure = context.Request.IsHttps, SameSite = SameSiteMode.Strict, Path = "/", Expires = expiry,
        });
    }

    private async Task End(Guid profile)
    {
        try
        {
            using var client = clients.CreateClient("coordinator");
            using var response = await client.PostAsJsonAsync("profiles/end", new ProfileKey(profile));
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

        // Общая cookie могла смениться в другой вкладке. Попытка сама по себе не даёт доступа.
        if (action is "poll" or "end" &&
            (!Guid.TryParse(context.Request.Headers["X-Research-Attempt"], out var expected) ||
             previous == null || previous.Attempt != expected))
        {
            return Results.Conflict();
        }

        if (action == "end")
        {
            previous?.Revocation.Cancel();
            // Не удаляем cookie поздним ответом после входа в соседней вкладке.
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
            previous?.Revocation.Cancel();
        }

        using var client = clients.CreateClient("coordinator");
        using var response = await client.PostAsJsonAsync("profiles/" + action, new ProfileKey(profile), context.RequestAborted);
        if (!response.IsSuccessStatusCode || await response.Content.ReadFromJsonAsync<LoginState>() is not { } state)
        {
            return Results.Unauthorized();
        }

        if (action == "begin")
        {
            var attempt = Guid.NewGuid();
            Issue(context, profile, attempt, null);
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

        if (!sessions.TryRemove(key, out var pending) || !pending.Valid)
        {
            return Results.Unauthorized();
        }

        pending.Revocation.Cancel();
        Issue(context, profile, pending.Attempt, state.Owner);
        return Results.Ok(new { connected = true, attempt = pending.Attempt });
    }
}
