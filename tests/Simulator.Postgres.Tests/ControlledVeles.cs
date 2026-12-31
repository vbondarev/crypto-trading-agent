using System.Net;
using Simulator.Application.Studies;
using System.Text.Json;

namespace Simulator.Postgres.Tests;

internal sealed class ControlledVeles : HttpMessageHandler
{
    internal static VelesLimit[] Modes => [new("SIMPLE", "count", true), new("profit.SINGLE", "percent"), new("stopLoss.indent", "percent")];
    internal int Calls;
    internal bool Denied;
    internal Action? OnCall;
    internal bool Loop;
    internal int Max = 100;
    internal static readonly string[] Names = ["list_bot_conditions", "list_available_signals", "get_bot",
        "list_backtests", "get_backtest", "get_backtest_statistics", "search_backtest_archive", "list_exchanges",
        "get_group_backtest_statistics", "list_presets", "get_preset", "list_settings_templates", "list_condition_templates"];

    internal static async Task Bind(string root, Guid profile, CancellationToken token)
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, profile.ToString("N"))).FullName;
        await File.WriteAllTextAsync(Path.Combine(folder, "access"), "synthetic", token);
        await File.WriteAllBytesAsync(Path.Combine(folder, "binding.json"), JsonSerializer.SerializeToUtf8Bytes(new
        {
            Owner = "owner", Profile = profile, Subject = "test", Endpoint = "https://example.invalid/mcp",
            Revision = "a", Expires = DateTimeOffset.UtcNow.AddMinutes(10), Permissions = Names,
            CredentialHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData("synthetic"u8)),
        }), token);
    }

    internal JsonElement Catalog() => JsonSerializer.SerializeToElement(new
    {
        format = new
        {
            operation = "OPERATION GREATER LESS CROSS_UP CROSS_DOWN",
            conditionGroups = "Up to 10 groups of up to 50 conditions",
            method = "CLOSE: evaluated on closed candles", timeFrame = "minutes, 1-129600", shift = "0-100",
        },
        indicators = new object[]
        {
            new { key = "CANDLE", @params = new { source = new { type = "dictionary", values = new[] { "CLOSE" } } } },
            new { key = "RSI", @params = new { length = new { min = 2, max = Max, type = "integer" } } },
        },
        signals = new[] { new { key = "SIGNAL_1" } },
    });

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        if (Denied)
        {
            return new(HttpStatusCode.Forbidden);
        }
        var body = await request.Content!.ReadFromJsonAsync<JsonElement>(token);
        var method = body.GetProperty("method").GetString();
        if (method == "notifications/initialized")
        {
            return new(HttpStatusCode.Accepted);
        }
        object Result()
        {
            if (method == "initialize")
            {
                return new { protocolVersion = "2025-06-18" };
            }
            if (method == "tools/list")
            {
                return new
                {
                    tools = Names.Append("preview_dca_bot_orders").Select(name => new { name,
                        inputSchema = name == "preview_dca_bot_orders" ? (object)new
                        {
                            properties = new { request = new { properties = new
                            {
                                settings = new { properties = new { type = new { @const = "SIMPLE" }, orders = new { type = "integer" } } },
                                profit = new { properties = new { type = new { @const = "SINGLE" }, percent = new { type = "number" } } },
                                stopLoss = new { properties = new { indent = new { type = "number" } } },
                            } } },
                        } : new { type = "object",
                        properties = new { id = new { }, page = new { }, size = new { }, groupId = new { }, profitType = new { } } } }),
                    nextCursor = Loop ? "again" : null,
                };
            }
            var input = body.GetProperty("params");
            var name = input.GetProperty("name").GetString();
            Interlocked.Increment(ref Calls);
            OnCall?.Invoke();
            object payload = name switch
            {
                "list_bot_conditions" => Catalog(),
                "get_backtest" => new { id = 42, status = "FINISHED", settings = new { leverage = 2 } },
                "get_backtest_statistics" => new { id = 42, netProfit = 881177, secret = "PRIVATE", connectionId = 999 },
                "get_group_backtest_statistics" => new { groupId = input.GetProperty("arguments").GetProperty("groupId").GetString(), results = new[] { new { roi = 8 } } },
                "search_backtest_archive" or "list_presets" or "list_backtests" => new { items = new[] { new { id = 42, status = "RUNNING", profit = 999 } },
                    page = input.GetProperty("arguments").GetProperty("page").GetInt32(), totalPages = 2 },
                _ => new { id = 42, key = "CONTROL", secret = "PRIVATE" },
            };
            return new { content = new[] { new { type = "text", text = JsonSerializer.Serialize(payload) } } };
        }
        return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { jsonrpc = "2.0", id = body.GetProperty("id"), result = Result() }) };
    }
}
