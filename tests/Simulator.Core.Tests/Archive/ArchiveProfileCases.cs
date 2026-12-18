using System.Text.Json;
using Simulator.Core.Replay;

namespace Simulator.Core.Tests.Archive;

internal static class ArchiveProfileCases
{
    private const string Prefix = "Simulator.Core.Tests.";

    public static IReadOnlyList<ArchiveCaseId> All { get; } =
    [
        Id("Application.LandingReplayTests.ArchivedAdaWindow"),
        Id("Replay.S01ReplayTests.ArchivedSolWindow"),
        Id("History.HistoryTests.ArchiveMatchesOracle"),
        Id("Replay.MoneyTests.HistoryMatchesReference"),
        Id("Replay.GridTests.HistoryMatchesReference"),
        Id("Signals.SignalTests.HistoricalActionsMatchReference"),
        Id("Replay.PartialExitTests.HistoricalPartialExitsMatchReference"),
        Id("Replay.TradeTickTests.HistoricalMinutesMatchReferenceWithAndWithoutTrades"),
        Id("Indicators.ClosedSeriesTests.HistoricalContinuousAndSplitSeriesMatchReferenceAndKeepTheirPrefix"),
        Id("Signals.SignalScheduleTests.HistoricalSignalsAndExecutionsMatchReference"),
        Id("Indicators.ResearchIndicatorTests.HistoricalCatalogAndSignalsMatchPinnedReference"),
        Id("Replay.ReplayStatisticsTests.BothSolUsdtReportsMatchReferenceAndCanBeExportedTogether"),
        Id("Replay.ReplayReuseTests.HistoricalBatchAndDiskHitMatchPinnedReference"),
        Id("Veles.VelesComparisonTests.FrozenXrpComparisonsMatchPinnedReference", "xrp-long"),
        Id("Veles.VelesComparisonTests.FrozenXrpComparisonsMatchPinnedReference", "xrp-short"),
        Id("Application.LandingReplayTests.AnnualFullCandle", "ADAUSDT-LONG"),
        Id("Application.LandingReplayTests.AnnualFullCandle", "ADAUSDT-SHORT"),
        Id("Application.LandingReplayTests.AnnualFullCandle", "SUIUSDT-LONG"),
        Id("Application.LandingReplayTests.AnnualFullCandle", "SUIUSDT-SHORT"),
        Id("Replay.ExitResearchTests.AnnualAndShortenedSolUsdtStudiesMatchPinnedReference", "annual"),
        Id("Replay.ExitResearchTests.AnnualAndShortenedSolUsdtStudiesMatchPinnedReference", "seven-days"),
        Id("Replay.ExitResearchTests.AnnualAndShortenedSolUsdtStudiesMatchPinnedReference", "two-days"),
        Id("Application.ExitResearchServiceTests.AnnualSolUsdtMatrixUsesVerifiedOriginalInputs"),
        Id("Application.VelesBacktestServiceTests.OriginalXrpReportsMatchPinnedReference", "XRPUSDT-LONG-418c6afbdfbf"),
        Id("Application.VelesBacktestServiceTests.OriginalXrpReportsMatchPinnedReference", "XRPUSDT-SHORT-55df830bda27"),
        Id("Archive.MayVelesArchiveTests.FullCandleMatchesVeles", "2013681691"),
        Id("Archive.MayVelesArchiveTests.FullCandleMatchesVeles", "2013681860"),
        Id("Archive.TickDataVelesArchiveTests.Veles2012654587ReplaysPartialTakeFromBybitTicks"),
        Id("Archive.FullCandlePartialVelesArchiveTests.Veles2013674506MatchesPartialExitsAndOpenPosition"),
        Id("Archive.FullCandlePartialVelesArchiveTests.Veles2013947762MatchesShortEntryAndTwoPartialTakes"),
        Id("Archive.FullCandleVelesMpuArchiveTests.Veles2013686512MatchesMpuAfterTwoFillsAndTakeAtOpen"),
        Id("Archive.TickDataVelesArchiveTests.Veles2014252380ReplaysAddAndTwoTakesToClose"),
    ];

    // Неизменяемая опись v1.0 создана до введения пространств имён по каталогам. Её имена нужны только для хеширования.
    public static IReadOnlyDictionary<ArchiveCaseId, ArchiveCaseId> RegistryCases { get; } =
        All.ToDictionary(id => id with { Test = Prefix + id.Test[(id.Test.IndexOf('.', Prefix.Length) + 1)..] });

    private static readonly Dictionary<ArchiveCaseId, (string[] Reports, string Mode, string[] Groups)> controls = new()
    {
        [Id("Application.LandingReplayTests.ArchivedAdaWindow")] =
            (["2014004008"], "Full Candle", ["SIMULATOR_ADA_WINDOW"]),
        [Id("Archive.MayVelesArchiveTests.FullCandleMatchesVeles", "2013681691")] =
            (["2013681691"], "Full Candle", ["SIMULATOR_VELES_MAY_ARCHIVE"]),
        [Id("Archive.MayVelesArchiveTests.FullCandleMatchesVeles", "2013681860")] =
            (["2013681860"], "Full Candle", ["SIMULATOR_VELES_MAY_ARCHIVE"]),
        [Id("Archive.TickDataVelesArchiveTests.Veles2012654587ReplaysPartialTakeFromBybitTicks")] =
            (["2012654587", "2014222720"], "Tick Data", ["SIMULATOR_VELES_TICK_DATA_ARCHIVE"]),
        [Id("Archive.TickDataVelesArchiveTests.Veles2014252380ReplaysAddAndTwoTakesToClose")] =
            (["2014252380"], "Tick Data", ["SIMULATOR_VELES_TICK_DATA_ARCHIVE", "SIMULATOR_VELES_TICK_CLOSED_ARCHIVE"]),
        [Id("Archive.FullCandlePartialVelesArchiveTests.Veles2013674506MatchesPartialExitsAndOpenPosition")] =
            (["2013674506"], "Full Candle", ["SIMULATOR_VELES_FULL_CANDLE_PARTIAL_ARCHIVE"]),
        [Id("Archive.FullCandlePartialVelesArchiveTests.Veles2013947762MatchesShortEntryAndTwoPartialTakes")] =
            (["2013947762"], "Full Candle", ["SIMULATOR_VELES_LINK_SHORT_ARCHIVE"]),
        [Id("Archive.FullCandleVelesMpuArchiveTests.Veles2013686512MatchesMpuAfterTwoFillsAndTakeAtOpen")] =
            (["2013686512"], "Full Candle", ["SIMULATOR_VELES_OPENING_TAKE_ARCHIVE"]),
    };

    private static readonly HashSet<string> controlReports = controls.Values.SelectMany(value => value.Reports).ToHashSet(StringComparer.Ordinal);

    public static bool HasApprovedVelesMetadata(ArchiveCaseId id, JsonElement item, string[] groups)
    {
        var single = item.TryGetProperty("veles_reference", out var reference) && reference.ValueKind != JsonValueKind.Null
            ? ReportId(reference) : null;
        var pair = item.TryGetProperty("veles_references", out var references) && references.ValueKind != JsonValueKind.Null
            ? references.EnumerateArray().Select(ReportId).ToArray() : null;
        if (!controls.TryGetValue(id, out var control))
        {
            return (single is null || !controlReports.Contains(single)) &&
                (pair is null || !controlReports.Overlaps(pair));
        }

        var reportsMatch = control.Reports.Length == 1
            ? single == control.Reports[0] && pair is null
            : single is null && pair is not null && pair.SequenceEqual(control.Reports);
        var period = item.GetProperty("utc_period");
        var start = period.GetProperty("start").GetDateTimeOffset();
        var end = period.GetProperty("end").GetDateTimeOffset();
        return reportsMatch && item.GetProperty("calculation").GetString() == control.Mode &&
            groups.SequenceEqual(control.Groups) && start.Offset == TimeSpan.Zero && end.Offset == TimeSpan.Zero && start < end;
    }

    private static string ReportId(JsonElement item) =>
        (item.ValueKind == JsonValueKind.String ? item.GetString() : item.GetRawText()) ??
            throw new InvalidDataException("Некорректный идентификатор отчёта Veles.");

    private static ArchiveCaseId Id(string test, string? variant = null) => new(Prefix + test, variant);
}
