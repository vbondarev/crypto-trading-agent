using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using Simulator.Core.Replay;
using Simulator.Core.Tests.References;

namespace Simulator.Core.Tests.Archive;

internal static class SimulatorArchive
{
    private const string Project = "tests/Simulator.Core.Tests/Simulator.Core.Tests.csproj";
    private static readonly JsonSerializerOptions receiptJson = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    public static async Task<int> RunAsync(string[] args)
    {
        try
        {
            if (args is ["--help"])
            {
                Console.WriteLine("--simulator-archive --profile <dir> --out <dir> [--benchmarks <json>] [--bybit <xml>]");
                return 0;
            }

            var options = ArchiveRunOptions.Parse(args);
            var testAssembly = typeof(SimulatorArchive).Assembly;
            if (testAssembly.GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration != "Release")
            {
                throw new InvalidOperationException("Архивная приёмка требует Release-сборку.");
            }

            if (!File.Exists(Project))
            {
                throw new FileNotFoundException("Запусти архивную приёмку из корня репозитория.", Project);
            }

            var registry = ArchiveRegistry.Verify(options.Profile);
            var assembly = Path.GetFullPath(testAssembly.Location);
            var hash = Hash(assembly);
            Console.WriteLine($"Проверено {registry.FileCount} архивных файлов.");
            var run = Directory.CreateDirectory(Path.Combine(options.Output, $"archive-{Guid.NewGuid():N}")).FullName;
            Console.WriteLine($"Каталог запуска {run}");
            var xmlPath = Path.Combine(run, "archive-results.xml");
            var coverage = Directory.CreateDirectory(Path.Combine(run, "coverage")).FullName;
            var exitCode = await RunMtpAsync(registry, run, options.Profile, coverage);
            if (exitCode != 0)
            {
                throw new InvalidDataException($"Строгий запуск xUnit/MTP завершился с кодом {exitCode}.");
            }

            if (Hash(assembly) != hash)
            {
                throw new InvalidDataException("Сборка изменилась во время архивной приёмки.");
            }

            var results = ArchiveRunReport.VerifyStrict(XDocument.Load(xmlPath), exitCode, assembly, ArchiveProfileCases.All);
            ReferenceCoverage.Verify(options.Profile, coverage);
            var report = new
            {
                Report = xmlPath,
                AssemblySha256 = hash,
                ArchiveProfile = ArchiveOnDemandReport.Summary(results),
                OnDemand = ArchiveOnDemandReport.Read(options.Benchmarks, options.Bybit, hash, assembly),
                Results = results,
            };
            var receipt = Path.Combine(run, "archive-acceptance.json");
            await File.WriteAllTextAsync(receipt, JsonSerializer.Serialize(report, receiptJson));
            Console.WriteLine($"Архивный профиль: {results.Count}/{ArchiveProfileCases.All.Count} Pass.");
            Console.WriteLine(receipt);
            return 0;
        }
        catch (Exception error) when (error is ArgumentException or IOException or InvalidDataException or UnauthorizedAccessException or
                                      InvalidOperationException or JsonException or XmlException or KeyNotFoundException or
                                      FormatException or System.ComponentModel.Win32Exception)
        {
            var status = error is FileNotFoundException or DirectoryNotFoundException ? "NEEDS_DATA" : "UNVERIFIED";
            Console.Error.WriteLine($"{status}: {error.Message}");
            return 1;
        }
    }

    private static async Task<int> RunMtpAsync(ArchiveRegistry registry, string run, string profile, string coverage)
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            UseShellExecute = false,
        };
        string[] arguments =
        [
            "test", "--project", Project, "-c", "Release", "--no-build", "--no-restore",
            "--minimum-expected-tests", ArchiveProfileCases.All.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "--", "--filter-trait", "Profile=Archive", "--fail-skips", "on",
            "--report-xunit-xml", "--results-directory", run, "--report-xunit-xml-filename", "archive-results.xml",
        ];
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        foreach (var (key, value) in registry.Environment)
        {
            start.Environment[key] = value;
        }

        start.Environment["SIMULATOR_LANDING_REQUIRED"] = "1";
        start.Environment[ReferenceCoverage.ProfileKey] = profile;
        start.Environment[ReferenceCoverage.ResultKey] = coverage;
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Не запустился xUnit/MTP.");
        await process.WaitForExitAsync();
        return process.ExitCode;
    }

    private static string Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }
}
