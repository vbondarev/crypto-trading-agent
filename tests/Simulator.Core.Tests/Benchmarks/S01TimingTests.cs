using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Simulator.Core.Replay;
using Simulator.Core.Tests.Fixtures;
using Xunit;

namespace Simulator.Core.Tests.Benchmarks;

public sealed class S01TimingTests
{
    public static bool Enabled => Environment.GetEnvironmentVariable("SIMULATOR_S01_BENCHMARK") == "1";

    [Fact(SkipUnless = nameof(Enabled), Skip = "Запускается по запросу через --simulator-benchmarks.")]
    public void MeasureSeries()
    {
        var configuration = typeof(ReplayEngine).Assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration;
        var testConfiguration = typeof(S01TimingTests).Assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration;
        if (configuration != "Release" || testConfiguration != "Release")
        {
            throw new InvalidOperationException("Для замеров S01 ядро и тестовый раннер должны быть собраны в Release.");
        }

        var fixture = Environment.GetEnvironmentVariable("SIMULATOR_S01_FIXTURE")
            ?? throw new InvalidOperationException("Отсутствует путь к фикстуре S01.");
        var side = Environment.GetEnvironmentVariable("SIMULATOR_SERIES_SIDE");
        var series = !string.IsNullOrEmpty(side);
        PreparedReplay Prepare()
        {
            if (!series)
            {
                return S01Fixture.Prepare(fixture);
            }

            using var file = JsonDocument.Parse(File.ReadAllBytes(fixture));
            return S01Fixture.Prepare(file.RootElement, side);
        }

        object Replay(PreparedReplay scenario) =>
            series ? ReplayEngine.RunSeries(scenario) : ReplayEngine.Run(scenario);

        using var input = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8);
        using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        PreparedReplay? prepared = null;

        while (input.ReadLine() is { } line)
        {
            var request = JsonSerializer.Deserialize<Request>(line, S01Fixture.Json)
                ?? throw new InvalidDataException("Пустой запрос измерения S01.");
            object response;
            if (request.Phase == "cold")
            {
                var start = Stopwatch.GetTimestamp();
                var scenario = Prepare();
                var afterPrepare = Stopwatch.GetTimestamp();
                var result = Replay(scenario);
                var afterReplay = Stopwatch.GetTimestamp();
                response = new
                {
                    prepare = Stopwatch.GetElapsedTime(start, afterPrepare).TotalMilliseconds,
                    replay = Stopwatch.GetElapsedTime(afterPrepare, afterReplay).TotalMilliseconds,
                    endToEnd = Stopwatch.GetElapsedTime(start, afterReplay).TotalMilliseconds,
                    result = LegacyResult(result),
                    runtime = Environment.Version.ToString(),
                    configuration,
                };
            }
            else
            {
                if (request.Iterations <= 0)
                {
                    throw new ArgumentException("Размер пакета должен быть положительным.");
                }

                if (request.Phase == "replay")
                {
                    prepared ??= Prepare();
                }

                Func<object> operation = request.Phase switch
                {
                    "prepare" => Prepare,
                    "replay" => () => Replay(prepared!),
                    "endToEnd" => () => Replay(Prepare()),
                    _ => throw new ArgumentException($"Неизвестная фаза: {request.Phase}."),
                };
                object? last = null;
                var start = Stopwatch.GetTimestamp();
                for (var i = 0; i < request.Iterations; i++)
                {
                    last = operation();
                }

                var elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                GC.KeepAlive(last);
                response = new { elapsedMs = elapsed };
            }
            output.WriteLine("S01_RESULT=" + JsonSerializer.Serialize(response, S01Fixture.Json));
        }
    }

    // S01 and S02.01 compare the complete JSON shape with their frozen fixtures.
    internal static object LegacyResult(object result) => result switch
    {
        SeriesResult x => new
        {
            x.Side, Trades = x.Trades.Select(LegacyTrade), x.Signals, Position = LegacyPosition(x.Position),
            x.Missed, x.SameBarReentriesBlocked, x.Fees, x.Realized, x.TotalNet, Minutes = LegacyMinutes(x.Minutes),
        },
        ReplayResult x => new
        {
            Trade = x.Trade is null ? null : LegacyTrade(x.Trade), Position = LegacyPosition(x.Position),
            x.Fees, x.TotalNet, x.EntryDeferred, x.EntryRejected, Minutes = LegacyMinutes(x.Minutes),
        },
        _ => throw new InvalidOperationException(),
    };

    private static object LegacyTrade(ClosedTrade x) => new
    {
        x.EntryMs, x.ExitMs, x.Side, x.Reason, x.FilledOrders, x.EntryPrice, x.ExitPrice, x.Quantity,
        x.PricePnl, x.EntryFee, x.ExitFee, x.Net,
    };

    private static object? LegacyPosition(OpenPosition? x) => x is null ? null : new
    {
        x.EntryMs, x.EntryPrice, x.Quantity, x.Net,
    };

    private static IEnumerable<object> LegacyMinutes(IEnumerable<MinuteState> minutes) => minutes.Select(x =>
        new { x.TimeMs, x.Equity, x.Realized, x.Quantity, x.MarkPrice });

    private sealed record Request(string Phase, int Iterations);
}
