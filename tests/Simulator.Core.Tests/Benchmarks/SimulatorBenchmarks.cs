using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Simulator.Core.Replay;
using Simulator.Core.Tests.Fixtures;
using Xunit;

namespace Simulator.Core.Tests.Benchmarks;

internal static class SimulatorBenchmarks
{
    private const string Prefix = "S01_RESULT=";
    private const int WarmupBatches = 2;
    private const int MeasuredBatches = 5;
    private static readonly TimeSpan timeout = TimeSpan.FromMinutes(2);

    public static async Task<int> RunAsync(string[] args)
    {
        try
        {
            if (args is ["--help"])
            {
                Console.WriteLine("--simulator-benchmarks [--list] [--filter <part>] [--out <file>]");
                return 0;
            }

            var options = BenchmarkOptions.Parse(args);
            var scenarios = BenchmarkCatalog.All()
                .Where(scenario => scenario.Id.Contains(options.Filter, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (scenarios.Length == 0)
            {
                throw new ArgumentException($"Фильтр {options.Filter} не совпал ни с одним сценарием.");
            }

            if (options.List)
            {
                foreach (var scenario in scenarios)
                {
                    Console.WriteLine(scenario.Id);
                }

                return 0;
            }

            var startedAt = DateTimeOffset.UtcNow;
            var results = new List<object>();
            foreach (var scenario in scenarios)
            {
                try
                {
                    results.Add(await MeasureAsync(scenario));
                    Console.WriteLine($"PASS {scenario.Id}");
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    throw new InvalidDataException($"{scenario.Id}: {Diagnostic(error)}", error);
                }
            }

            var assembly = typeof(SimulatorBenchmarks).Assembly.Location;
            using var file = File.OpenRead(assembly);
            var report = new
            {
                startedAt,
                framework = Environment.Version.ToString(),
                configuration = "Release",
                assemblySha256 = Convert.ToHexStringLower(SHA256.HashData(file)),
                unit = "ms",
                results,
            };
            var output = Path.GetFullPath(options.Output);
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            await File.WriteAllTextAsync(output, JsonSerializer.Serialize(report, new JsonSerializerOptions(S01Fixture.Json) { WriteIndented = true }));
            Console.WriteLine(output);
            return 0;
        }
        catch (Exception error) when (error is ArgumentException or IOException or InvalidDataException or JsonException or UnauthorizedAccessException or
                                      InvalidOperationException or TimeoutException or System.ComponentModel.Win32Exception)
        {
            Console.Error.WriteLine(Diagnostic(error));
            return 1;
        }
    }

    internal static void VerifySyntheticSeries(string input, JsonElement expected)
    {
        var replay = S01Fixture.Prepare(input);
        var actual = S01TimingTests.LegacyResult(ReplayEngine.Run(replay));
        VerifyExpected(expected, JsonSerializer.SerializeToElement(actual, S01Fixture.Json), "result");
    }

    private static async Task<object> MeasureAsync(BenchmarkScenario scenario)
    {
        scenario.Input.Verify();
        // Keep the measured child cold and fail before starting its timer.
        if (scenario.Input.Directory == TestFixtures.DirectoryFor("S01"))
        {
            VerifySyntheticSeries(scenario.Environment["SIMULATOR_S01_FIXTURE"],
                BenchmarkInput.ReadJson(Path.Combine(scenario.Input.Directory, scenario.ColdExpectation!)));
        }

        if (scenario.Method == typeof(ReplayReuseTimingTests).FullName + ".Measure" && scenario.Name == "disk")
        {
            _ = new Simulator.Core.Replay.HistoricalReplayManifest(Path.Combine(scenario.Input.Directory, "full.json")).Load();
        }

        var startInfo = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        startInfo.ArgumentList.Add(typeof(SimulatorBenchmarks).Assembly.Location);
        startInfo.ArgumentList.Add("-method");
        startInfo.ArgumentList.Add(scenario.Method);
        foreach (var (key, value) in scenario.Environment)
        {
            startInfo.Environment[key] = value;
        }

        if (scenario.ArchiveVariable is not null)
        {
            startInfo.Environment[scenario.ArchiveVariable] = scenario.Input.Directory;
        }

        DirectoryInfo? cache = null;
        if (scenario.Method == typeof(ReplayReuseTimingTests).FullName + ".Measure" && scenario.Name == "disk")
        {
            cache = Directory.CreateTempSubdirectory("simulator-benchmark-");
            startInfo.Environment["SIMULATOR_REUSE_CACHE"] = cache.FullName;
        }

        try
        {
            using var process = new Process { StartInfo = startInfo };
            var start = Stopwatch.GetTimestamp();
            process.Start();
            var errors = process.StandardError.ReadToEndAsync();
            var log = new Queue<string>();

            try
            {
                var cold = await RequestAsync(process, log, "cold", 1);
                var coldProcessMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                BenchmarkColdEvidence.Verify(scenario, cold);
                if (scenario.ColdExpectation is { } expectation)
                {
                    VerifyExpected(BenchmarkInput.ReadJson(Path.Combine(scenario.Input.Directory, expectation)), cold.GetProperty("result"), "result");
                }
                else if (!(await RequestAsync(process, log, "verify", 1)).GetProperty("verified").GetBoolean())
                {
                    throw new InvalidDataException("Исполнение не совпало с закреплёнными ожиданиями.");
                }

                JsonElement? observation = scenario.Observation is { } phase
                    ? await RequestAsync(process, log, phase, 1)
                    : null;
                var timings = new List<BenchmarkTiming>();
                foreach (var name in scenario.Phases)
                {
                    var iterations = 1;
                    while (iterations < 4096 && await ElapsedAsync(process, log, name, iterations) < 10)
                    {
                        iterations *= 2;
                    }

                    for (var i = 0; i < WarmupBatches; i++)
                    {
                        _ = await ElapsedAsync(process, log, name, iterations);
                    }

                    var samples = new double[MeasuredBatches];
                    for (var i = 0; i < samples.Length; i++)
                    {
                        samples[i] = await ElapsedAsync(process, log, name, iterations) / iterations;
                    }

                    Array.Sort(samples);
                    timings.Add(new(name, iterations, samples.Length, samples[0], samples[samples.Length / 2], samples[^1]));
                }

                process.StandardInput.Close();
                var rest = process.StandardOutput.ReadToEndAsync();
                using var exitTimeout = new CancellationTokenSource(timeout);
                await process.WaitForExitAsync(exitTimeout.Token);
                if (process.ExitCode != 0)
                {
                    throw new InvalidDataException($"Код завершения {process.ExitCode}. {await rest}");
                }

                var coldOperations = scenario.ColdExpectation is null ? null : scenario.Phases.ToDictionary(
                    field => field, field => cold.GetProperty(field).GetDouble());
                return new
                {
                    scenario.Id,
                    scenario.Method,
                    scenario.Name,
                    verified = true,
                    coldProcessMs,
                    coldOperations,
                    timings,
                    observation,
                };
            }
            catch (Exception error)
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }

                await process.WaitForExitAsync();
                throw new InvalidDataException($"{error.Message}{Environment.NewLine}{string.Join(Environment.NewLine, log)}{await errors}", error);
            }
        }
        finally
        {
            cache?.Delete(recursive: true);
        }
    }

    private static async Task<double> ElapsedAsync(Process process, Queue<string> log, string phase, int iterations)
    {
        var elapsed = (await RequestAsync(process, log, phase, iterations)).GetProperty("elapsedMs").GetDouble();
        return double.IsFinite(elapsed) && elapsed > 0
            ? elapsed
            : throw new InvalidDataException($"Фаза {phase} не вернула положительное время.");
    }

    private static async Task<JsonElement> RequestAsync(Process process, Queue<string> log, string phase, int iterations)
    {
        using var requestTimeout = new CancellationTokenSource(timeout);
        var token = requestTimeout.Token;
        var request = JsonSerializer.Serialize(new { phase, iterations });
        try
        {
            await process.StandardInput.WriteLineAsync(request.AsMemory(), token);
            await process.StandardInput.FlushAsync(token);
            while (await process.StandardOutput.ReadLineAsync(token) is { } line)
            {
                if (line.StartsWith(Prefix, StringComparison.Ordinal))
                {
                    using var document = JsonDocument.Parse(line[Prefix.Length..]);
                    return document.RootElement.Clone();
                }

                log.Enqueue(line);
                if (log.Count > 40)
                {
                    log.Dequeue();
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw new TimeoutException($"Таймаут фазы {phase}.");
        }

        throw new InvalidDataException($"Тестовый процесс не вернул результат для фазы {phase}.");
    }

    private static void VerifyExpected(JsonElement expected, JsonElement actual, string field)
    {
        Assert.True(expected.ValueKind == actual.ValueKind, $"{field}: неожиданный тип результата.");
        switch (expected.ValueKind)
        {
            case JsonValueKind.Object:
                Assert.Equal(expected.EnumerateObject().Count(), actual.EnumerateObject().Count());
                foreach (var item in expected.EnumerateObject())
                {
                    VerifyExpected(item.Value, actual.GetProperty(item.Name), $"{field}.{item.Name}");
                }

                break;
            case JsonValueKind.Array:
                Assert.Equal(expected.GetArrayLength(), actual.GetArrayLength());
                for (var i = 0; i < expected.GetArrayLength(); i++)
                {
                    VerifyExpected(expected[i], actual[i], $"{field}[{i}]");
                }

                break;
            case JsonValueKind.Number:
                if (expected.TryGetInt64(out var integer) && actual.TryGetInt64(out var other))
                {
                    Assert.True(integer == other, $"{field}: ожидалось {integer}, получено {other}.");
                }
                else
                {
                    Assert.True(Math.Abs(expected.GetDouble() - actual.GetDouble()) <= 1e-9, $"{field}: ожидалось {expected}, получено {actual}.");
                }

                break;
            default:
                Assert.True(JsonElement.DeepEquals(expected, actual), $"{field}: ожидалось {expected}, получено {actual}.");
                break;
        }
    }

    private static string Diagnostic(Exception error) => error switch
    {
        FileNotFoundException or DirectoryNotFoundException => $"NEEDS_DATA: {error.Message}",
        InvalidDataException when error.InnerException is not null => error.Message,
        InvalidDataException or InvalidDataException or JsonException or UnauthorizedAccessException or KeyNotFoundException =>
            $"UNVERIFIED: {error.Message}",
        _ => error.Message,
    };

    private sealed record BenchmarkTiming(string Phase, int IterationsPerBatch, int Samples, double MinMs, double MedianMs, double MaxMs);
}
