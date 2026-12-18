using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Simulator.Application.Backtests;
using Simulator.Core.Indicators;
using Simulator.Core.Replay;
using Simulator.Core.Signals;
using Simulator.Core.Tests.Fixtures;
using Xunit;

namespace Simulator.Core.Tests.Replay;

public sealed partial class BacktestTradeTickTests
{
    [Fact]
    public void BacktestUsesOriginalTickOrderAndReportsSourceHash()
    {
        using var files = new BacktestFiles();
        var service = new BacktestService();
        var tickRequest = BacktestConfigLoader.Load(files.WriteConfig());
        var events = new List<GridEvent>();

        var tickReplay = service.Run(tickRequest, events.Add);
        var tickDecision = Assert.Single(events, e => e.Kind == "trade_tick_order");
        Assert.Equal("take_first", tickDecision.Decision);
        Assert.Equal("TP", Assert.Single(tickReplay.Report.Replay.Trades).Reason);
        Assert.Equal(files.TickMinute + PreparedReplay.MinuteMs, tickDecision.TimeMs);
        Assert.Equal(files.TickHash, tickReplay.InputSha256["ticks.json"]);

        var candleReplay = service.Run(BacktestConfigLoader.Load(files.WriteConfig(withTicks: false)));
        Assert.Equal("STOP", Assert.Single(candleReplay.Report.Replay.Trades).Reason);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BacktestValidatesTicksOutsideRequestedSubwindowBeforeFiltering(bool valid)
    {
        using var files = new BacktestFiles(valid);
        var request = BacktestConfigLoader.Load(files.WriteConfig());
        var subwindow = request with { End = DateTimeOffset.FromUnixTimeMilliseconds(files.TickMinute) };
        var service = new BacktestService();

        if (valid)
        {
            var result = service.Run(subwindow);
            Assert.Empty(result.Report.Replay.Trades);
            Assert.Equal(files.TickHash, result.InputSha256["ticks.json"]);
        }
        else
        {
            var error = Assert.Throws<InvalidDataException>(() => service.Run(subwindow));
            Assert.Contains($"Trade ticks {files.TickMinute}", error.Message);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DirectAndCachedLoadingVerifyTickSources(bool missing)
    {
        using var files = new BacktestFiles();
        var config = files.WriteConfig();
        var manifest = new HistoricalReplayManifest(config);
        var direct = manifest.Load();
        Assert.False(manifest.LoadCached().CandleCacheHit);
        var warm = manifest.LoadCached();
        Assert.True(warm.CandleCacheHit);
        Assert.Equal(Assert.Single(direct.TradeTicks).Trades, Assert.Single(warm.TradeTicks).Trades);

        var request = BacktestConfigLoader.Load(config);
        var service = new BacktestService();
        var path = Path.Combine(Path.GetDirectoryName(config)!, "ticks.json");
        if (missing)
        {
            File.Delete(path);
            Assert.Throws<FileNotFoundException>(() => manifest.Load());
            Assert.Throws<FileNotFoundException>(() => manifest.LoadCached());
            Assert.Throws<FileNotFoundException>(() => service.Run(request));
        }
        else
        {
            File.AppendAllText(path, " ");
            Assert.Contains("ticks.json: SHA-256 mismatch", Assert.Throws<InvalidDataException>(() => manifest.Load()).Message);
            Assert.Contains("ticks.json: SHA-256 mismatch", Assert.Throws<InvalidDataException>(() => manifest.LoadCached()).Message);
            Assert.Contains("ticks.json: SHA-256 mismatch", Assert.Throws<InvalidDataException>(() => service.Run(request)).Message);
        }
    }
}
