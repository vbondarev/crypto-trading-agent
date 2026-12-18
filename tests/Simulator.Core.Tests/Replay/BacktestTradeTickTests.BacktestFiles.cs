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
    private sealed class BacktestFiles : IDisposable
    {
        private static readonly JsonSerializerOptions Json = new()
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
            Converters = { new JsonStringEnumConverter() },
        };
        private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("simulator-ticks-");
        private readonly MoneyFixture fixture;
        private readonly JsonObject data;
        private readonly JsonObject tickSpec;

        internal BacktestFiles(bool valid = true)
        {
            var scenario = TestFixtures.Case(TestFixtures.DirectoryFor("S02.07"), "sub-ms-take-first");
            fixture = MoneyFixture.Read(scenario.GetProperty("input"));
            var minute = Assert.Single(fixture.TickMinutes!);
            TickMinute = minute.StartMs;
            var instrument = new JsonArray(new JsonObject
            {
                ["symbol"] = "TESTUSDT", ["contractType"] = "LinearPerpetual", ["settleCoin"] = "USDT",
                ["priceFilter"] = new JsonObject { ["tickSize"] = "0.01" },
                ["lotSizeFilter"] = new JsonObject { ["qtyStep"] = "0.01", ["minOrderQty"] = "0.01", ["minNotionalValue"] = "5" },
            });
            object[] Bar(Candle candle, bool isTrade)
            {
                object[] prices = [candle.StartMs, candle.Open, candle.High, candle.Low, candle.Close];
                return isTrade ? [.. prices, candle.StartMs == TickMinute ? minute.Volume : 0, 0] : prices;
            }
            var before = fixture.Trade[0] with { StartMs = fixture.Start - PreparedReplay.MinuteMs };
            data = new JsonObject
            {
                ["source_interval_minutes"] = 1,
                ["instrument"] = Asset("instrument.json", instrument),
                ["trade"] = new JsonArray(Asset("trade.json", fixture.Trade.Prepend(before).Select(c => Bar(c, true)).ToArray())),
                ["mark"] = new JsonArray(Asset("mark.json", fixture.Mark.Prepend(before).Select(c => Bar(c, false)).ToArray())),
                ["funding"] = new JsonArray(Asset("rates.json", Array.Empty<object>())),
                ["warm"] = new JsonObject(),
            };
            tickSpec = Asset("ticks.json", minute.Ticks.Select(tick => new object[]
            {
                tick.TimeSeconds, valid ? tick.Symbol : "OTHERUSDT", tick.Price, tick.Quantity,
            }).ToArray());
            tickSpec["minute_ms"] = TickMinute;
        }

        internal long TickMinute { get; }
        internal string TickHash => tickSpec["sha256"]!.GetValue<string>();

        internal string WriteConfig(bool withTicks = true)
        {
            var input = data.DeepClone().AsObject();
            if (withTicks)
            {
                input["trade_ticks"] = new JsonArray(tickSpec.DeepClone());
            }

            var candle = new SignalOperand(new(ClosedValueKind.Candle, 1));
            var zero = new SignalOperand(new(ClosedValueKind.Constant) { Constant = 0 });
            var strategy = new SignalStrategy(SignalScheduleMode.UnionCloses,
                new([[new(candle, SignalOperator.GreaterThan, zero)]]))
            {
                Exit = new([[new(candle, SignalOperator.LessThan, zero)]]),
            };
            var config = new JsonObject
            {
                ["format"] = "simulator-dotnet-backtest", ["schema_version"] = 1,
                ["market"] = new JsonObject
                {
                    ["symbol"] = "TESTUSDT", ["contractType"] = "LinearPerpetual", ["settleCoin"] = "USDT",
                },
                ["period"] = new JsonObject { ["start_ms"] = fixture.Start, ["end_ms"] = fixture.End },
                ["data"] = input,
                ["options"] = JsonSerializer.SerializeToNode(fixture.Options, Json),
                ["strategy"] = JsonSerializer.SerializeToNode(strategy, Json),
            };
            var path = Path.Combine(directory.FullName, withTicks ? "ticks-config.json" : "candle-config.json");
            File.WriteAllText(path, config.ToJsonString());
            return path;
        }

        private JsonObject Asset<T>(string name, T value)
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(value);
            File.WriteAllBytes(Path.Combine(directory.FullName, name), bytes);
            return new JsonObject { ["path"] = name, ["sha256"] = Convert.ToHexStringLower(SHA256.HashData(bytes)) };
        }

        public void Dispose() => directory.Delete(recursive: true);
    }
}
