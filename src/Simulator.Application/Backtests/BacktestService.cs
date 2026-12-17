using System.Collections.Frozen;
using Simulator.Core.History;
using Simulator.Core.Replay;
using Simulator.Core.Signals;
using Simulator.Core.Veles;

namespace Simulator.Application.Backtests;

public sealed record BacktestResult(string Symbol, SignalStrategy Strategy, ReplayReport Report,
    IReadOnlyDictionary<string, string> InputSha256)
{
    public DateTimeOffset StartUtc => DateTimeOffset.FromUnixTimeMilliseconds(Report.StartMs);
    public DateTimeOffset EndUtc => DateTimeOffset.FromUnixTimeMilliseconds(Report.EndMs);
}

public sealed class BacktestService
{
    public BacktestResult Run(BacktestRequest request, Action<GridEvent>? observe = null) =>
        RunCore(request, observe, requireCompleteFunding: false).Result;

    internal (BacktestResult Result, FundingCoverage Funding, IReadOnlyDictionary<ReplaySignalStage, SignalStageCoverage> Signals)
        RunVerified(BacktestRequest request)
    {
        var replay = RunCore(request, null, requireCompleteFunding: true);
        return (replay.Result, replay.Funding, replay.Signals);
    }

    internal (BacktestResult Result, FundingCoverage Funding, IReadOnlyDictionary<ReplaySignalStage, SignalStageCoverage> Signals,
        Func<long, VelesLocalTrace?>? Trace) RunComparison(BacktestRequest request, HistoricalReplayManifest manifest) =>
        RunCore(request, null, requireCompleteFunding: false, comparisonManifest: manifest);

    private static (BacktestResult Result, FundingCoverage Funding, IReadOnlyDictionary<ReplaySignalStage, SignalStageCoverage> Signals,
        Func<long, VelesLocalTrace?>? Trace) RunCore(BacktestRequest request, Action<GridEvent>? observe,
        bool requireCompleteFunding, HistoricalReplayManifest? comparisonManifest = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.ManifestPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Symbol);
        ArgumentNullException.ThrowIfNull(request.Options);
        ArgumentNullException.ThrowIfNull(request.Strategy);
        var fee = request.ServiceFeeModel;
        fee?.Validate(request.ManifestPath);

        if (request.Start >= request.End || request.Start.UtcTicks % TimeSpan.TicksPerMinute != 0
            || request.End.UtcTicks % TimeSpan.TicksPerMinute != 0)
        {
            throw new ArgumentException($"Expected an ordered window on UTC minute boundaries: [{request.Start:O}, {request.End:O}).",
                nameof(request));
        }

        var start = request.Start.ToUnixTimeMilliseconds();
        var end = request.End.ToUnixTimeMilliseconds();
        var manifest = comparisonManifest ?? new HistoricalReplayManifest(request.ManifestPath);
        if (!string.Equals(request.Symbol, manifest.Symbol, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"{request.ManifestPath}: expected market {request.Symbol}, archive market is {manifest.Symbol}.");
        }

        if (start < manifest.Start || end > manifest.End)
        {
            throw new InvalidDataException($"{request.ManifestPath}: requested UTC window [{request.Start.UtcDateTime:O}, {request.End.UtcDateTime:O}) " +
                $"is outside archive window [{manifest.Start}, {manifest.End}) in Unix milliseconds.");
        }

        var tickData = request.Options.Calculation == "Tick Data";
        var history = manifest.Load(includeCandleOpen: tickData);
        var coverage = history.Window.Coverage;
        if (requireCompleteFunding && (start != manifest.Start || end != manifest.End || coverage.Status != "COMPLETE"))
        {
            throw new InvalidDataException($"{request.ManifestPath}: funding coverage {coverage.Status} for {request.Symbol} " +
                $"at [{request.Start:O}, {request.End:O}), expected {coverage.Expected}, observed {coverage.Observed}.");
        }

        var tickBatches = history.TradeTicks.Where(batch => batch.StartMs >= start && batch.StartMs < end).ToArray();
        var dataset = new ReplayDataset(history.Data, start, end, history.Window.Trade[0].Prices.StartMs, manifest.Symbol, tickBatches,
            includeCandleOpen: tickData);
        var schedule = dataset.Schedule(new(manifest.Symbol, start, end, request.Options, request.Strategy));
        var input = schedule.PrepareReplay(dataset);
        var reportOptions = fee is null ? new ReplayReportOptions() : new ReplayReportOptions(fee.MonthlyCapUsdt, fee.PositiveGrossShare);
        if (comparisonManifest is not null)
        {
            reportOptions = reportOptions with { TrackReferenceMpu = true };
        }

        var report = ReplayEngine.RunReport(input, options: reportOptions, onMinute: null, observe: observe);
        return (new(manifest.Symbol, request.Strategy, report, manifest.Sources), coverage,
            requireCompleteFunding || comparisonManifest is not null
                ? schedule.Stages.ToDictionary(pair => pair.Key, pair => pair.Value.Coverage)
                : FrozenDictionary<ReplaySignalStage, SignalStageCoverage>.Empty,
            comparisonManifest is null ? null : time => VelesLocalTrace.Capture(input, time, schedule));
    }
}
