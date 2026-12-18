using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Simulator.Application.Backtests;
using Simulator.Core.History;
using Simulator.Core.Replay;
using Simulator.Core.Signals;

namespace Simulator.Application.Bybit;

public sealed class BybitBacktestService
{
    private const string ConfigName = "backtest.json";
    private static readonly JsonSerializerOptions ArchiveJson = new() { WriteIndented = true };
    private readonly BybitHistoryCollector collector;

    public BybitBacktestService(HttpClient client) : this(client, 1000, 200)
    {
    }

    internal BybitBacktestService(HttpClient client, int candleLimit, int fundingLimit)
    {
        ArgumentNullException.ThrowIfNull(client);
        collector = new(client, candleLimit, fundingLimit);
    }

    public async Task<BacktestResult> RunAsync(BybitBacktestRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Symbol);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.TemplatePath);
        if (request.Symbol.Any(ch => !char.IsAsciiLetterUpper(ch) && !char.IsAsciiDigit(ch)))
        {
            throw new ArgumentException("Expected an uppercase Bybit symbol.", nameof(request));
        }

        if (request.HistoryStart >= request.Start || request.Start >= request.End || request.End > DateTimeOffset.UtcNow
            || request.HistoryStart < DateTimeOffset.UnixEpoch || request.HistoryStart.UtcTicks % TimeSpan.TicksPerMinute != 0
            || request.Start.UtcTicks % TimeSpan.TicksPerMinute != 0 || request.End.UtcTicks % TimeSpan.TicksPerMinute != 0)
        {
            throw new ArgumentException("Expected closed UTC minutes, with history starting before the requested window.", nameof(request));
        }

        cancellationToken.ThrowIfCancellationRequested();
        var staged = Stage(request.OutputDirectory);
        try
        {
            var template = await LoadTemplateAsync(request.TemplatePath, cancellationToken).ConfigureAwait(false);
            var manifest = await collector.CollectAsync(request, staged.Directory, cancellationToken).ConfigureAwait(false);
            foreach (var field in new[] { "market", "period", "data" })
            {
                template[field] = manifest[field]!.DeepClone();
            }

            await WriteJsonAsync(Path.Combine(staged.Directory, "manifest.json"), manifest, cancellationToken).ConfigureAwait(false);
            var configPath = Path.Combine(staged.Directory, ConfigName);
            await WriteJsonAsync(configPath, template, cancellationToken).ConfigureAwait(false);
            var result = await WriteReportAsync(configPath, Path.Combine(staged.Directory, "report"), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            Directory.Move(staged.Directory, staged.Destination);
            return result;
        }
        finally
        {
            if (Directory.Exists(staged.Directory))
            {
                Directory.Delete(staged.Directory, recursive: true);
            }
        }
    }

    public BacktestResult Replay(string configPath, string reportDirectory, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var staged = Stage(reportDirectory);
        try
        {
            var bytes = File.ReadAllBytes(configPath);
            var replay = Calculate(configPath);
            var result = WriteReport(configPath, staged.Directory, bytes, File.ReadAllBytes(configPath), replay);
            cancellationToken.ThrowIfCancellationRequested();
            Directory.Move(staged.Directory, staged.Destination);
            return result;
        }
        finally
        {
            if (Directory.Exists(staged.Directory))
            {
                Directory.Delete(staged.Directory, recursive: true);
            }
        }
    }

    private static async Task<JsonObject> LoadTemplateAsync(string path, CancellationToken cancellation)
    {
        var bytes = await File.ReadAllBytesAsync(path, cancellation).ConfigureAwait(false);
        try
        {
            using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { AllowDuplicateProperties = false });
            BacktestConfigLoader.ReadTemplate(document.RootElement, path);
            return JsonNode.Parse(bytes)!.AsObject();
        }
        catch (JsonException error)
        {
            throw new InvalidDataException($"{path}: {error.Message}", error);
        }
    }

    private static (string Directory, string Destination) Stage(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var destination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (Path.Exists(destination))
        {
            throw new IOException($"Destination already exists: {destination}");
        }

        var parent = Path.GetDirectoryName(destination)
            ?? throw new ArgumentException("Expected a new output directory.", nameof(path));
        var directory = Path.Combine(parent, $".bybit-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        return (directory, destination);
    }

    private static Task WriteJsonAsync(string path, JsonObject content, CancellationToken cancellation) =>
        File.WriteAllTextAsync(path, content.ToJsonString(ArchiveJson), cancellation);

    private static async Task<BacktestResult> WriteReportAsync(string configPath, string reportDirectory, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var bytes = await File.ReadAllBytesAsync(configPath, cancellation).ConfigureAwait(false);
        var replay = Calculate(configPath);
        var current = await File.ReadAllBytesAsync(configPath, cancellation).ConfigureAwait(false);
        return WriteReport(configPath, reportDirectory, bytes, current, replay);
    }

    private static (BacktestResult result, FundingCoverage funding, IReadOnlyDictionary<ReplaySignalStage, SignalStageCoverage> signals) Calculate(string configPath)
    {
        var request = BacktestConfigLoader.Load(configPath);
        (BacktestResult result, FundingCoverage funding, IReadOnlyDictionary<ReplaySignalStage, SignalStageCoverage> signals) replay;
        try
        {
            replay = new BacktestService().RunVerified(request);
        }
        catch (Exception error) when (error is InvalidDataException or FileNotFoundException or DirectoryNotFoundException)
        {
            throw new InvalidDataException($"{configPath}: {request.Symbol} [{request.Start:O}, {request.End:O}): {error.Message}", error);
        }

        return replay;
    }

    private static BacktestResult WriteReport(string configPath, string reportDirectory, byte[] bytes, byte[] current,
        (BacktestResult result, FundingCoverage funding, IReadOnlyDictionary<ReplaySignalStage, SignalStageCoverage> signals) replay)
    {
        var (result, funding, signals) = replay;
        if (!bytes.AsSpan().SequenceEqual(current))
        {
            throw new InvalidDataException($"{configPath}: configuration changed during replay.");
        }

        using var document = JsonDocument.Parse(bytes);
        var root = document.RootElement;
        var evidence = new ReplayArtifactEvidence(root, Convert.ToHexStringLower(SHA256.HashData(bytes)),
            new Dictionary<string, string>(), result.InputSha256, []);
        ReplayArtifactWriter.Write(reportDirectory, evidence, [
            new("configured", result.Strategy.Mode, result.Report, root.GetProperty("options"), signals, funding),
        ]);
        return result;
    }
}
