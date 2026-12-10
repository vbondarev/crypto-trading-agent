using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Simulator.Core;
using Xunit;

namespace Simulator.Core.Tests;

public sealed class S01TimingTests
{
    public static bool Enabled => Environment.GetEnvironmentVariable("SIMULATOR_S01_BENCHMARK") == "1";

    [Fact(SkipUnless = nameof(Enabled), Skip = "Запускается скриптом измерения S01 и S02.01.")]
    public void MeasureSol014()
    {
        var configuration = typeof(ReplayEngine).Assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration;
        var testConfiguration = typeof(S01TimingTests).Assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration;
        if (configuration != "Release" || testConfiguration != "Release")
            throw new InvalidOperationException("Для замеров S01 ядро и тестовый раннер должны быть собраны в Release.");

        var fixture = Environment.GetEnvironmentVariable("SIMULATOR_S01_FIXTURE")
            ?? throw new InvalidOperationException("Отсутствует путь к фикстуре S01.");
        var side = Environment.GetEnvironmentVariable("SIMULATOR_SERIES_SIDE");
        var series = !string.IsNullOrEmpty(side);
        PreparedReplay Prepare()
        {
            if (!series)
                return S01Fixture.Prepare(fixture);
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
                    result,
                    runtime = Environment.Version.ToString(),
                    configuration,
                };
            }
            else
            {
                if (request.Iterations <= 0)
                    throw new ArgumentException("Размер пакета должен быть положительным.");
                if (request.Phase == "replay")
                    prepared ??= Prepare();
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
                    last = operation();
                var elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                GC.KeepAlive(last);
                response = new { elapsedMs = elapsed };
            }
            output.WriteLine("S01_RESULT=" + JsonSerializer.Serialize(response, S01Fixture.Json));
        }
    }

    private sealed record Request(string Phase, int Iterations);
}
