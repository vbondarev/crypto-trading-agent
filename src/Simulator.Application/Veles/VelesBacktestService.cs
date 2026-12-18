using System.Security.Cryptography;
using System.Text.Json;
using Simulator.Application.Backtests;
using Simulator.Application.Research;
using Simulator.Core.Replay;
using Simulator.Core.Veles;

namespace Simulator.Application.Veles;

public sealed class VelesBacktestService
{
    public VelesBacktestResult Run(string configPath, VerifiedResearchFile summary, VerifiedResearchFile journal,
        string outputDirectory, VelesRounding balanceRounding = VelesRounding.Auto,
        VelesRounding headerRounding = VelesRounding.Auto, VelesRounding mpuRounding = VelesRounding.Auto)
    {
        var reference = VelesEvidence.ReadSummary(VelesEvidence.ReadVerified(summary.Path, summary.Sha256));
        var journalCsv = VelesEvidence.ReadVerifiedJournal(journal.Path, journal.Sha256);
        var path = Path.GetFullPath(configPath);
        var bytes = File.ReadAllBytes(path);
        using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { AllowDuplicateProperties = false });
        var config = BacktestConfigLoader.ReadTemplate(document.RootElement, path);
        var manifest = new HistoricalReplayManifest(path, bytes);
        var request = BacktestConfigLoader.CreateRequest(config, manifest, path);
        var (result, funding, signals, trace) = new BacktestService().RunComparison(request, manifest);
        const string name = "configured";
        var rules = new VelesComparisonOptions(request.Options.Calculation, request.Options.Exit,
            request.Options.FirstOrderOffset != 0, balanceRounding, headerRounding, mpuRounding);
        var comparison = VelesComparison.Compare([VelesLocalRun.FromReport(name, result.Report)], reference, journalCsv, rules, trace)!;
        var evidence = new ReplayArtifactEvidence(document.RootElement, Convert.ToHexStringLower(SHA256.HashData(bytes)),
            new Dictionary<string, string>
            {
                ["veles_summary"] = summary.Sha256.ToLowerInvariant(),
                ["veles_journal"] = journal.Sha256.ToLowerInvariant(),
            }, result.InputSha256, []);
        ResearchReportDirectory.Write(outputDirectory, directory => ReplayArtifactWriter.Write(directory, evidence, [
            new(name, result.Strategy.Mode, result.Report, document.RootElement.GetProperty("options"), signals, funding),
        ], comparison));
        return new(result, comparison);
    }
}
