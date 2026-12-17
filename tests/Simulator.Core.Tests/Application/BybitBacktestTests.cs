using System.Globalization;
using System.Net;
using System.Text.Json;
using Simulator.Application.Backtests;
using Simulator.Application.Bybit;
using Simulator.Application.Storage;
using Simulator.Core.History;
using Simulator.Core.Replay;
using Xunit;

namespace Simulator.Core.Tests.Application;

public sealed class BybitBacktestTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 9, 7, 58, 0, TimeSpan.Zero);
    private const long Minute = 60_000;

    [Fact]
    public async Task DownloadsValidatesAndSavesReproducibleBacktest()
    {
        using var files = new Files();
        using var transport = new Responses();
        using var client = new HttpClient(transport);
        var request = files.Request;
        var service = new BybitBacktestService(client, candleLimit: 2, fundingLimit: 1);

        var result = await service.RunAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(3, transport.Calls.Count(path => path.EndsWith("/kline", StringComparison.Ordinal)));
        Assert.Equal(3, transport.Calls.Count(path => path.EndsWith("/mark-price-kline", StringComparison.Ordinal)));
        Assert.Equal(2, transport.Calls.Count(path => path.EndsWith("/funding/history", StringComparison.Ordinal)));
        Assert.Equal("SOLUSDT", result.Symbol);
        Assert.Equal(Start.ToUnixTimeMilliseconds(), Assert.Single(result.Report.EntrySignals));
        var trade = Assert.Single(result.Report.Replay.Trades);
        Assert.Equal(Start.ToUnixTimeMilliseconds(), trade.EntryMs);
        Assert.Equal(request.End.ToUnixTimeMilliseconds(), trade.ExitMs);
        Assert.Equal("TP", trade.Reason);
        Assert.Equal(1, trade.Quantity, 9);
        Assert.Equal(5, trade.PricePnl, 9);
        Assert.Equal(-.1, trade.Funding, 9);
        Assert.Equal(4.9, trade.Net, 9);
        Assert.Equal(1, result.Report.Statistics.ServiceFee, 9);
        Assert.Equal(3.9, result.Report.Statistics.EconomicNet, 9);

        var configPath = Path.Combine(request.OutputDirectory, "backtest.json");
        using var config = JsonDocument.Parse(File.ReadAllBytes(configPath));
        Assert.Equal("SOLUSDT", config.RootElement.GetProperty("market").GetProperty("symbol").GetString());
        Assert.Equal(new BacktestServiceFeeModel(2, .2), BacktestConfigLoader.Load(configPath).ServiceFeeModel);
        var history = new HistoricalReplayManifest(Path.Combine(request.OutputDirectory, "manifest.json")).Load();
        Assert.Equal(request.HistoryStart.ToUnixTimeMilliseconds(), history.Window.Trade[0].Prices.StartMs);
        Assert.Equal(new FundingCoverage("COMPLETE", 2, 2, 0, 0), history.Window.Coverage);
        var reportDirectory = Path.Combine(request.OutputDirectory, "report");
        var names = new[] { "configured-equity.csv", "configured-signals.json", "configured-trades.csv", "results.json" };
        Assert.Equal(names, Directory.GetFiles(reportDirectory).Select(Path.GetFileName).Order().ToArray());
        using var report = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(reportDirectory, "results.json")));
        Assert.Equal(result.InputSha256.Count, report.RootElement.GetProperty("inputs_sha256").EnumerateObject().Count());
        Assert.Contains("4.9", File.ReadAllText(Path.Combine(reportDirectory, "configured-trades.csv")), StringComparison.Ordinal);

        transport.DisableNetwork = true;
        var replayDirectory = Path.Combine(files.Root, "repeat");
        var repeated = service.Replay(configPath, replayDirectory);
        Assert.Equivalent(result, repeated, strict: true);
        foreach (var name in names)
        {
            Assert.Equal(File.ReadAllBytes(Path.Combine(reportDirectory, name)), File.ReadAllBytes(Path.Combine(replayDirectory, name)));
        }

        using var flatClient = new HttpClient(new Responses("flat-warm"));
        var withoutSignal = await new BybitBacktestService(flatClient, 2, 1)
            .RunAsync(request with { OutputDirectory = Path.Combine(files.Root, "flat") }, TestContext.Current.CancellationToken);
        Assert.Empty(withoutSignal.Report.EntrySignals);
        Assert.Empty(withoutSignal.Report.Replay.Trades);

        var source = result.InputSha256.Keys.First(path => path.StartsWith("kline-", StringComparison.Ordinal));
        File.AppendAllText(Path.Combine(request.OutputDirectory, source), " ");
        var corrupted = Path.Combine(files.Root, "corrupted");
        Assert.Contains("SHA-256 mismatch", Assert.Throws<InvalidDataException>(() => service.Replay(configPath, corrupted)).Message);
        Assert.False(Directory.Exists(corrupted));
    }

    [Theory]
    [InlineData("gap", "incomplete candles")]
    [InlineData("duplicate", "duplicate candle minute")]
    [InlineData("page-failure", "mark-price-kline")]
    [InlineData("missing-funding", "funding coverage INCOMPLETE")]
    public async Task InvalidSourceDoesNotPublishOutput(string fault, string expected)
    {
        using var files = new Files();
        using var client = new HttpClient(new Responses(fault));
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => new BybitBacktestService(client, 2, 1)
            .RunAsync(files.Request, TestContext.Current.CancellationToken));
        Assert.Contains(expected, error.Message);
        Assert.False(Directory.Exists(files.Request.OutputDirectory));
        Assert.Empty(Directory.GetDirectories(files.Root));
    }

    [Fact]
    public async Task WindowWithoutFundingPointSucceeds()
    {
        using var files = new Files();
        using var client = new HttpClient(new Responses());
        var request = files.Request with { Start = Start.AddMinutes(1), End = Start.AddMinutes(2) };
        var result = await new BybitBacktestService(client, 2, 1).RunAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(0, result.Report.Replay.Funding);
        var archive = new HistoricalReplayManifest(Path.Combine(request.OutputDirectory, "manifest.json")).Load();
        Assert.Equal(new FundingCoverage("COMPLETE", 0, 0, 0, 0), archive.Window.Coverage);
    }

    [Theory]
    [InlineData("simulator-dotnet-backtest", 2)]
    [InlineData("simulator-reference-backtest", 1)]
    public async Task RejectsUnsupportedTemplateBeforeDownloading(string format, int version)
    {
        using var files = new Files();
        using var transport = new Responses { DisableNetwork = true };
        using var client = new HttpClient(transport);
        var path = files.Request.TemplatePath;
        var config = File.ReadAllText(path)
            .Replace("simulator-dotnet-backtest", format, StringComparison.Ordinal)
            .Replace("\"schema_version\": 1", FormattableString.Invariant($"\"schema_version\": {version}"), StringComparison.Ordinal);
        File.WriteAllText(path, config);
        await Assert.ThrowsAsync<InvalidDataException>(() => new BybitBacktestService(client)
            .RunAsync(files.Request, TestContext.Current.CancellationToken));
        Assert.Empty(transport.Calls);
        Assert.Empty(Directory.GetDirectories(files.Root));
    }

    [Fact]
    public async Task CancellationAndExistingDestinationLeaveNothingIncomplete()
    {
        using var files = new Files();
        using var cancellation = new CancellationTokenSource();
        using var client = new HttpClient(new Responses(cancel: cancellation));
        var service = new BybitBacktestService(client, 2, 1);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.RunAsync(files.Request, cancellation.Token));
        Assert.Empty(Directory.GetDirectories(files.Root));

        Directory.CreateDirectory(files.Request.OutputDirectory);
        var marker = Path.Combine(files.Request.OutputDirectory, "existing.txt");
        File.WriteAllText(marker, "keep");
        await Assert.ThrowsAsync<IOException>(() => service.RunAsync(files.Request, TestContext.Current.CancellationToken));
        Assert.Equal("keep", File.ReadAllText(marker));
    }

    public static bool LiveBybit => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SIMULATOR_BYBIT_OUTPUT"));

    [Fact(SkipUnless = nameof(LiveBybit), Skip = "Set SIMULATOR_BYBIT_OUTPUT to a new directory for the public Bybit check.")]
    public async Task PublicBybitBacktest()
    {
        using var files = new Files();
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        var request = files.Request with { OutputDirectory = Environment.GetEnvironmentVariable("SIMULATOR_BYBIT_OUTPUT")! };
        var result = await new BybitBacktestService(client)
            .RunAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(request.Start, result.StartUtc);
        Assert.Equal(request.End, result.EndUtc);
        Assert.True(File.Exists(Path.Combine(request.OutputDirectory, "report", "results.json")));
    }

    private sealed class Files : IDisposable
    {
        private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("simulator-bybit-");

        internal Files()
        {
            var template = Path.Combine(Root, "template.json");
            File.WriteAllText(template, """
                {
                  "format": "simulator-dotnet-backtest",
                  "schema_version": 1,
                  "market": { "symbol": "OLDUSDT" },
                  "period": { "start_ms": 0, "end_ms": 60000 },
                  "data": { "instrument": { "path": "missing.json" } },
                  "options": { "budget": 100, "leverage": 1, "maker_fee": 0, "taker_fee": 0, "take_profit": 0.05 },
                  "strategy": {
                    "mode": "UnionCloses",
                    "entry": { "groups": [[{
                      "operator": "LessThan",
                      "left": { "spec": { "kind": "Candle", "interval_minutes": 1, "field": "Close" } },
                      "right": { "spec": { "kind": "Constant", "constant": 95 } }
                    }]] },
                    "exit": { "groups": [[{
                      "operator": "LessThan",
                      "left": { "spec": { "kind": "Candle", "interval_minutes": 1, "field": "Close" } },
                      "right": { "spec": { "kind": "Constant", "constant": 0 } }
                    }]] }
                  },
                  "service_fee_model": { "monthly_cap_usdt": 2, "positive_gross_share": 0.2 }
                }
                """);
            Request = new("SOLUSDT", Start, Start.AddMinutes(4), Start.AddMinutes(-1), template, Path.Combine(Root, "run"));
        }

        internal string Root => directory.FullName;
        internal BybitBacktestRequest Request { get; }
        public void Dispose() => directory.Delete(recursive: true);
    }

    private sealed class Responses(string? fault = null, CancellationTokenSource? cancel = null) : HttpMessageHandler
    {
        internal List<string> Calls { get; } = [];
        internal bool DisableNetwork { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.False(DisableNetwork);
            var uri = request.RequestUri!;
            Assert.Equal("api.bybit.com", uri.Host);
            Assert.Null(request.Headers.Authorization);
            Calls.Add(uri.AbsolutePath);
            var query = uri.Query.TrimStart('?').Split('&').Select(pair => pair.Split('='))
                .ToDictionary(parts => parts[0], parts => parts[1]);
            Assert.Equal("linear", query["category"]);
            Assert.Equal("SOLUSDT", query["symbol"]);
            long Bound(string field) => long.Parse(query[field], CultureInfo.InvariantCulture);
            object rows;
            if (uri.AbsolutePath.EndsWith("/instruments-info", StringComparison.Ordinal))
            {
                rows = new[] { new
                {
                    symbol = "SOLUSDT", contractType = "LinearPerpetual", settleCoin = "USDT", fundingInterval = 2,
                    priceFilter = new { tickSize = "0.01" },
                    lotSizeFilter = new { qtyStep = "0.01", minOrderQty = "0.01" },
                } };
            }
            else if (uri.AbsolutePath.EndsWith("/funding/history", StringComparison.Ordinal))
            {
                var timestamps = new[] { Start.AddMinutes(2).ToUnixTimeMilliseconds(), Start.ToUnixTimeMilliseconds() };
                rows = timestamps.Where(time => fault != "missing-funding" && Bound("startTime") <= time && time <= Bound("endTime"))
                    .Take((int)Bound("limit")).Select(time => new
                    {
                        symbol = "SOLUSDT", fundingRateTimestamp = time.ToString(CultureInfo.InvariantCulture), fundingRate = "0.001",
                    }).ToArray();
            }
            else
            {
                var isTrade = uri.AbsolutePath.EndsWith("/kline", StringComparison.Ordinal);
                if (isTrade && cancel is not null)
                {
                    cancel.Cancel();
                    cancellationToken.ThrowIfCancellationRequested();
                }
                if (!isTrade && fault == "page-failure")
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
                }

                var page = new List<string[]>();
                for (var time = Bound("start"); time <= Bound("end"); time += Minute)
                {
                    var stamp = time.ToString(CultureInfo.InvariantCulture);
                    var warm = isTrade && time < Start.ToUnixTimeMilliseconds() && fault != "flat-warm";
                    var price = warm ? "90" : "100";
                    var high = isTrade && time == Start.AddMinutes(3).ToUnixTimeMilliseconds() ? "106" : price;
                    page.Add(isTrade ? [stamp, price, high, price, price, "2", "200"] : [stamp, price, high, price, price]);
                }
                if (isTrade && fault == "gap")
                {
                    page.RemoveAt(0);
                }

                if (isTrade && fault == "duplicate")
                {
                    page.Add(page[0]);
                }

                page.Reverse();
                rows = page;
            }
            var payload = JsonSerializer.Serialize(new { retCode = 0, result = new { category = "linear", list = rows } });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(payload) });
        }
    }
}
