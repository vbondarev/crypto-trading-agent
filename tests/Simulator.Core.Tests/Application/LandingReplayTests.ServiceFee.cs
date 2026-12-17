using System.Text.Json;
using System.Text.Json.Nodes;
using Simulator.Application.Backtests;
using Xunit;

namespace Simulator.Core.Tests.Application;

public sealed partial class LandingReplayTests
{
    [Theory]
    [InlineData(50, .2)]
    [InlineData(50, 0)]
    [InlineData(0, .2)]
    [InlineData(0, 0)]
    public void BacktestServiceUsesFeeModelFromSavedConfigAndTypedRequest(double cap, double share)
    {
        var oldRequest = BacktestConfigLoader.Load(MigratedConfigPath("ada"));
        var service = new BacktestService();
        var baseline = service.Run(oldRequest).Report;
        Assert.Null(oldRequest.ServiceFeeModel);
        Assert.Equal(0, baseline.Statistics.ServiceFee);
        Assert.Equal(baseline.Replay.TotalNet, baseline.Statistics.EconomicNet);
        var gross = Assert.Single(baseline.Replay.Trades).PricePnl;
        Assert.True(gross > 0);

        var model = new BacktestServiceFeeModel(cap, share);
        var savedReport = WithFeeConfig(
            $$"""{"monthly_cap_usdt":{{JsonSerializer.Serialize(cap)}},"positive_gross_share":{{JsonSerializer.Serialize(share)}}}""",
            path =>
            {
                var request = BacktestConfigLoader.Load(path);
                Assert.Equal(model, request.ServiceFeeModel);
                return service.Run(request).Report;
            });
        var typedReport = service.Run(oldRequest with { ServiceFeeModel = model }).Report;
        foreach (var report in new[] { savedReport, typedReport })
        {
            var fee = Math.Min(cap, share * gross);
            Assert.Equal(fee, report.Statistics.ServiceFee, 10);
            Assert.Equal(baseline.Replay.TotalNet, report.Replay.TotalNet);
            Assert.Equal(report.Replay.TotalNet - fee, report.Statistics.EconomicNet, 10);
        }
    }

    [Theory]
    [InlineData("-1", "monthly_cap_usdt")]
    [InlineData("1e309", "monthly_cap_usdt")]
    [InlineData("-1", "positive_gross_share")]
    [InlineData("1e309", "positive_gross_share")]
    public void BacktestConfigLoaderReportsInvalidFeeField(string value, string field)
    {
        var cap = field == "monthly_cap_usdt" ? value : "50";
        var share = field == "positive_gross_share" ? value : "0.2";
        var error = Assert.Throws<InvalidDataException>(() =>
            WithFeeConfig($$"""{"monthly_cap_usdt":{{cap}},"positive_gross_share":{{share}}}""", BacktestConfigLoader.Load));
        Assert.Contains("backtest.json", error.Message);
        Assert.Contains($"service_fee_model.{field}", error.Message);
    }

    [Theory]
    [InlineData(-1, .2, "monthly_cap_usdt")]
    [InlineData(double.PositiveInfinity, .2, "monthly_cap_usdt")]
    [InlineData(50, -1, "positive_gross_share")]
    [InlineData(50, double.NaN, "positive_gross_share")]
    public void BacktestServiceRejectsInvalidTypedFeeModel(double cap, double share, string field)
    {
        var request = ShortAdaRequest() with { ServiceFeeModel = new(cap, share) };
        var error = Assert.Throws<InvalidDataException>(() => new BacktestService().Run(request));
        Assert.Contains(request.ManifestPath, error.Message);
        Assert.Contains($"service_fee_model.{field}", error.Message);
    }

    private static T WithFeeConfig<T>(string model, Func<string, T> run)
    {
        var source = MigratedConfigPath("ada");
        var document = JsonNode.Parse(File.ReadAllText(source))!;
        var data = document["data"]!;
        var inputs = new[] { data["instrument"]! }.Concat(
            new[] { "trade", "mark", "funding" }.SelectMany(kind => data[kind]!.AsArray().Select(file => file!)));
        foreach (var file in inputs)
        {
            file["path"] = Path.GetFullPath(file["path"]!.GetValue<string>(), Path.GetDirectoryName(source)!);
        }

        document["service_fee_model"] = JsonNode.Parse(model);

        var directory = Directory.CreateTempSubdirectory("simulator-fee-");
        try
        {
            var path = Path.Combine(directory.FullName, "backtest.json");
            File.WriteAllText(path, document.ToJsonString());
            return run(path);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
