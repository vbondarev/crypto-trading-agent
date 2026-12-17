using System.Security.Cryptography;
using System.Text.Json;
using Simulator.Core.Exits;
using Simulator.Core.Replay;

namespace Simulator.Application.Research;

public sealed class ExitResearchService
{
    public ExitResearchInputs Load(VerifiedResearchFile history, VerifiedResearchFile signals)
    {
        var csv = signals.Read();
        var manifest = new HistoricalReplayManifest(history.Path, history.Read());
        var archive = manifest.Load();
        if (archive.Data.FundingIntervalMinutes is not int interval || interval <= 0)
        {
            throw new InvalidDataException($"{history.Path}: missing or invalid instrument funding interval.");
        }

        var data = new ExitResearchData(archive.Window.Trade, archive.Window.Mark, manifest.Start, manifest.End,
            archive.Data.Instrument, archive.Data.Funding, interval, archive.Data.Warm);
        return new(manifest.Symbol, data, csv, manifest.Sources, history.Sha256.ToLowerInvariant(), signals.Sha256.ToLowerInvariant());
    }

    public ExitMatrixResult RunMatrix(ExitResearchInputs inputs, ExitResearchPlan plan, string outputDirectory)
    {
        var boundPlan = plan with { Pairs = plan.Pairs.Select(pair => pair with { Entries = inputs.Verify(pair.Entries) }).ToArray() };
        var result = ExitResearch.RunMatrix(inputs.Data, boundPlan);
        ResearchReportDirectory.Write(outputDirectory, directory =>
        {
            WriteSummary(directory, inputs, boundPlan, new
            {
                result.ValidationStartMs,
                result.CombinationsPerPair,
                result.Pairs,
            });
            ResearchReportDirectory.WriteJson(directory, "matrix.json", result.Matrix);
            ResearchReportDirectory.WriteJson(directory, "trades.json", result.Trades);
        });
        return result;
    }

    public FixedExitComparison CompareFixed(ExitResearchInputs inputs, FrozenEntrySignals signals, ReplayOptions engine,
        double near, double far, int referenceHorizonMinutes, double strongThreshold, string outputDirectory)
    {
        var entries = inputs.Verify(signals);
        var result = ExitResearch.CompareFixed(inputs.Data, entries, engine, near, far, referenceHorizonMinutes, strongThreshold);
        ResearchReportDirectory.Write(outputDirectory, directory =>
        {
            WriteSummary(directory, inputs, new { Entries = entries, Engine = engine, Near = near, Far = far, ReferenceHorizonMinutes = referenceHorizonMinutes,
                StrongThreshold = strongThreshold }, new
            {
                Near = Summarize(result.Near),
                Far = Summarize(result.Far),
                result.PairedRetention,
            });
            ResearchReportDirectory.WriteJson(directory, "trades.json", new { Near = result.Near.Trades, Far = result.Far.Trades });
            ResearchReportDirectory.WriteJson(directory, "equity.json", new { Near = result.Near.EquityCurve, Far = result.Far.EquityCurve });
        });
        return result;
    }

    private static object Summarize(FixedExitStudy study) => new
    {
        study.Name,
        study.NetUsdtPerOriginalSignal,
        study.NetUsdt,
        study.DrawdownUsdt,
        study.MedianHours,
        study.Retention,
        study.RetentionStrong,
        study.OutsideReference,
        study.CutoffCensored,
    };

    private static void WriteSummary(string directory, ExitResearchInputs inputs, object plan, object result)
    {
        var planBytes = JsonSerializer.SerializeToUtf8Bytes(plan, ResearchReportDirectory.Json);
        File.WriteAllBytes(Path.Combine(directory, "plan.json"), planBytes);
        using var planDocument = JsonDocument.Parse(planBytes);
        ResearchReportDirectory.WriteJson(directory, "results.json", new
        {
            Status = "DRAFT / NO_TRADE_READY",
            inputs.Symbol,
            inputs.StartMs,
            inputs.EndMs,
            inputs.Data.FundingRecords,
            Build = typeof(ExitResearchService).Assembly.GetName().Version?.ToString(),
            inputs.ManifestSha256,
            inputs.SignalsSha256,
            InputsSha256 = inputs.Sources,
            PlanSha256 = Convert.ToHexStringLower(SHA256.HashData(planBytes)),
            Plan = planDocument.RootElement,
            Result = result,
        });
    }
}
