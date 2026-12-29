using System.Net;

using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Serilog;
using Simulator.Application.Storage.ResearchInstructions;
using Simulator.Application.Studies;
using Simulator.Contracts.Diagnostics;
using Simulator.DatabaseHosting.Extensions;
using Simulator.Hosting.Extensions;
using Simulator.WebApi.Controllers;
using Simulator.WebApi.Extensions;
using Simulator.WebApi.Integrations;
using Xunit;

namespace Simulator.Postgres.Tests;

public sealed partial class TechnicalFlowTests
{
    private sealed class LoginStub : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { owner = "owner", url = "about:blank", code = "TEST" }),
            });
    }

    private async Task<TechnicalArchive.Grant> CheckArchive((string Id, TechnicalReport Report)[] runs,
        int window, TechnicalArchive.Grant? expired, CancellationToken token)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = Path.GetDirectoryName(Fixture.Settings) });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var services = builder.Services;
        services.AddStorage(_ => Connection);
        services.AddHttpPresentation<ResearchController>();
        services.AddScoped<ResearchService>();
        services.AddSingleton<IInstructions>(new UnavailableInstructions());
        services.AddSingleton(_ => new ResearchJournal(new LoggerConfiguration()));
        services.AddSingleton<DeliveryReceipts>();
        services.AddSingleton<TechnicalArchive>();
        services.AddSingleton(Options(window));
        services.AddSingleton(sp => new BrowserSessions(sp.GetRequiredService<IHttpClientFactory>(), true));
        services.AddHttpClient("coordinator", c => c.BaseAddress = new Uri("http://localhost"))
            .ConfigurePrimaryHttpMessageHandler(() => new LoginStub());
        await using var app = builder.Build();
        app.UseResearchAccess();
        app.MapPost("/api/v1/auth/{action}", (string action, HttpContext context, BrowserSessions sessions) =>
            sessions.Exchange(context, action));
        app.MapControllers();
        app.MapPost("/mcp/archive/{id}", TechnicalArchive.Read);
        await app.StartAsync(token);
        using var browser = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        using var coordinator = new HttpClient { BaseAddress = browser.BaseAddress };
        browser.DefaultRequestHeaders.Add("Origin", app.Urls.Single());
        browser.DefaultRequestHeaders.Add("X-Research-Auth", "1");
        var login = await browser.PostAsync("/api/v1/auth/begin", null, token);
        var attempt = (await login.Content.ReadFromJsonAsync<JsonElement>(token)).GetProperty("attempt");
        browser.DefaultRequestHeaders.Add("X-Research-Attempt", attempt.GetString());
        (await browser.PostAsync("/api/v1/auth/poll", null, token)).EnsureSuccessStatusCode();
        const string archivePath = "/api/v1/research/strategies";
        Assert.Equal(HttpStatusCode.Unauthorized, (await coordinator.GetAsync(archivePath, token)).StatusCode);
        if (expired == null)
        {
            Assert.Empty((await browser.GetFromJsonAsync<JsonElement>(archivePath, token)).EnumerateArray());
            await using var scope = app.Services.CreateAsyncScope();
            var registry = scope.ServiceProvider.GetRequiredService<StrategySearch.IStrategyRegistry>();
            var job = new StrategySearch.StrategyJob("owner", Guid.Parse(runs[0].Id), "test");
            var candidate = new StrategySearch.StrategyCandidate(new("test", "volume", [new("entry", ["close"], [])]),
                new("H1", "fixture", "full", "1", 0.1m, 0));
            foreach (var rejected in new[] { false, true })
            {
                var next = candidate with { Terms = candidate.Terms with { FeePercent = rejected ? 0.2m : 0.1m } };
                var lease = await registry.ReserveAsync(job, next, token);
                Assert.NotNull(lease);
                if (lease.NeedsBuild)
                {
                    Assert.True(await registry.BuiltAsync(job, lease.AttemptId, token));
                }
                Assert.True(await registry.FinishAsync(job, lease.AttemptId, new("test", new(1, 2, 3), rejected), token));
                Assert.Null(await registry.ReserveAsync(job, next, token));
            }
            await registry.NoCandidatesAsync("owner", Guid.Parse(runs[1].Id), token);
        }
        var strategies = await browser.GetFromJsonAsync<JsonElement>(archivePath, token);
        Assert.Equal(2, strategies.GetArrayLength());
        Assert.Empty(strategies[0].GetProperty("cards").EnumerateArray());
        Assert.Equal(2, strategies[1].GetProperty("checked").GetInt32());
        Assert.Equal(1, strategies[1].GetProperty("rejected").GetInt32());
        Assert.Equal(2, strategies[1].GetProperty("cards").GetArrayLength());
        Assert.False(strategies[1].TryGetProperty("owner", out _));
        async Task<TechnicalArchive.Grant> Issue(string id)
        {
            var reply = await browser.PostAsync($"/api/v1/research/{id}/technical/grant", null, token);
            return (await reply.Content.ReadFromJsonAsync<TechnicalArchive.Grant>(token))!;
        }

        if (expired != null)
        {
            Assert.Equal(HttpStatusCode.NotFound,
                (await coordinator.PostAsJsonAsync("/mcp/archive/" + runs[0].Id, expired, token)).StatusCode);
        }
        foreach (var (id, report) in runs)
        {
            var path = $"/api/v1/research/{id}/technical";
            Assert.Equal(HttpStatusCode.Unauthorized, (await coordinator.GetAsync(path, token)).StatusCode);
            var view = await browser.GetFromJsonAsync<JsonElement>(path, token);
            Assert.Equal(report.Structure.Configuration == Options(window).Fingerprint,
                view.GetProperty("labels").ValueKind == JsonValueKind.Object);
            var legacy = report.Structure.Configuration is "old-fingerprint" or "v6-fingerprint" or "v7-fingerprint";
            if (id == runs[^1].Id)
            {
                var verdict = view.GetProperty("statistics").GetProperty("verdict");
                Assert.Empty(verdict.GetProperty("directions").EnumerateArray());
                Assert.Equal("Мало данных для сравнения", verdict.GetProperty("explanation").GetString());
                var archive = (await browser.GetFromJsonAsync<JsonElement>("/api/v1/research", token)).GetProperty("archive");
                var archived = Assert.Single(archive.EnumerateArray(), r => r.GetProperty("id").GetString() == id);
                Assert.Equal("v8-hypotheses", archived.GetProperty("apiVersion").GetString());
                Assert.Equal(report.Conclusion, archived.GetProperty("conclusion").GetString());
                // Обе строки поиска принадлежат другим исследованиям.
                Assert.DoesNotContain(strategies.EnumerateArray(), s =>
                    s.GetProperty("form").GetProperty("start").GetDateTimeOffset() == DateTimeOffset.UnixEpoch.AddDays(73));
            }
            if (legacy)
            {
                var overview = await browser.GetFromJsonAsync<JsonElement>("/api/v1/research", token);
                var archived = Assert.Single(overview.GetProperty("archive").EnumerateArray(), r => r.GetProperty("id").GetString() == id);
                var detail = await browser.GetFromJsonAsync<JsonElement>($"/api/v1/research/{id}", token);
                foreach (var snapshot in new[] { archived, detail })
                {
                    Assert.Equal(report.Conclusion, snapshot.GetProperty("conclusion").GetString());
                    foreach (var field in new[] { "previousExposure", "issued", "statistics", "explorations" })
                    {
                        Assert.False(snapshot.TryGetProperty(field, out _), field);
                    }
                }
                Assert.False(view.TryGetProperty("statistics", out _));
                Assert.DoesNotContain("extraRsi", view.GetProperty("result").GetRawText());
            }
            if (window == 3 && id == runs[0].Id && Environment.GetEnvironmentVariable("EXPORT_SYNTHETIC_STRUCTURE") == "1")
            {
                await File.WriteAllTextAsync(Path.Combine(AppContext.BaseDirectory, "technical-example.json"), view.GetRawText(), token);
                foreach (var section in new[] { "market", "events" })
                {
                    var data = await browser.GetStringAsync($"/api/v1/research/{id}/{section}", token);
                    await File.WriteAllTextAsync(Path.Combine(AppContext.BaseDirectory, section + "-example.json"), data, token);
                }
            }
            if (report.Episodes == null)
            {
                Assert.False(view.GetProperty("result").TryGetProperty("episodes", out _));
            }
            var expected = JsonSerializer.Serialize(report);
            Assert.Equal(expected, JsonSerializer.Serialize(view.GetProperty("result").Deserialize<TechnicalReport>(JsonSerializerOptions.Web)));
            var grant = await Issue(id);
            var other = runs.First(r => r.Id != id);
            Assert.Equal(HttpStatusCode.NotFound,
                (await coordinator.PostAsJsonAsync("/mcp/archive/" + other.Id, grant, token)).StatusCode);
            var response = await coordinator.PostAsJsonAsync("/mcp/archive/" + id, grant, token);
            var body = await response.Content.ReadAsStringAsync(token);
            Assert.Equal(expected, JsonSerializer.Serialize(TechnicalReport.Decode(body)));
            if (legacy)
            {
                Assert.DoesNotContain("extraRsi", body);
                Assert.False(JsonSerializer.Deserialize<JsonElement>(body).TryGetProperty("statistics", out _));
            }
            Assert.Equal(HttpStatusCode.NotFound,
                (await coordinator.PostAsJsonAsync("/mcp/archive/" + id, grant, token)).StatusCode);
        }
        var pending = await Issue(runs[0].Id);
        await app.StopAsync(token);
        return pending;
    }
}
