using System.Text.Json;

namespace Simulator.Core.Tests;

internal static class ArchiveProfileCases
{
    private const string Prefix = "Simulator.Core.Tests.";

    public static IReadOnlyList<ArchiveCaseId> All { get; } =
    [
        Id("LandingReplayTests.ArchivedAdaWindow"),
        Id("S01ReplayTests.ArchivedSolWindow"),
        Id("HistoryTests.ArchiveMatchesOracle"),
        Id("MoneyTests.HistoryMatchesReference"),
        Id("GridTests.HistoryMatchesReference"),
        Id("SignalTests.HistoricalActionsMatchReference"),
        Id("PartialExitTests.HistoricalPartialExitsMatchReference"),
        Id("TradeTickTests.HistoricalMinutesMatchReferenceWithAndWithoutTrades"),
        Id("ClosedSeriesTests.HistoricalContinuousAndSplitSeriesMatchReferenceAndKeepTheirPrefix"),
        Id("SignalScheduleTests.HistoricalSignalsAndExecutionsMatchReference"),
        Id("ResearchIndicatorTests.HistoricalCatalogAndSignalsMatchPinnedReference"),
        Id("ReplayStatisticsTests.BothSolUsdtReportsMatchReferenceAndCanBeExportedTogether"),
        Id("ReplayReuseTests.HistoricalBatchAndDiskHitMatchPinnedReference"),
        Id("VelesComparisonTests.FrozenXrpComparisonsMatchPinnedReference", "xrp-long"),
        Id("VelesComparisonTests.FrozenXrpComparisonsMatchPinnedReference", "xrp-short"),
        Id("LandingReplayTests.AnnualFullCandle", "ADAUSDT-LONG"),
        Id("LandingReplayTests.AnnualFullCandle", "ADAUSDT-SHORT"),
        Id("LandingReplayTests.AnnualFullCandle", "SUIUSDT-LONG"),
        Id("LandingReplayTests.AnnualFullCandle", "SUIUSDT-SHORT"),
        Id("ExitResearchTests.AnnualAndShortenedSolUsdtStudiesMatchPinnedReference", "annual"),
        Id("ExitResearchTests.AnnualAndShortenedSolUsdtStudiesMatchPinnedReference", "seven-days"),
        Id("ExitResearchTests.AnnualAndShortenedSolUsdtStudiesMatchPinnedReference", "two-days"),
        Id("ExitResearchServiceTests.AnnualSolUsdtMatrixUsesVerifiedOriginalInputs"),
        Id("VelesBacktestServiceTests.OriginalXrpReportsMatchPinnedReference", "XRPUSDT-LONG-418c6afbdfbf"),
        Id("VelesBacktestServiceTests.OriginalXrpReportsMatchPinnedReference", "XRPUSDT-SHORT-55df830bda27"),
        Id("MayVelesArchiveTests.FullCandleMatchesVeles", "2013681691"),
        Id("MayVelesArchiveTests.FullCandleMatchesVeles", "2013681860"),
        Id("TickDataVelesArchiveTests.Veles2012654587ReplaysPartialTakeFromBybitTicks"),
        Id("FullCandlePartialVelesArchiveTests.Veles2013674506MatchesPartialExitsAndOpenPosition"),
        Id("FullCandlePartialVelesArchiveTests.Veles2013947762MatchesShortEntryAndTwoPartialTakes"),
        Id("FullCandleVelesMpuArchiveTests.Veles2013686512MatchesMpuAfterTwoFillsAndTakeAtOpen"),
        Id("TickDataVelesArchiveTests.Veles2014252380ReplaysAddAndTwoTakesToClose"),
    ];

    private static readonly Dictionary<ArchiveCaseId, (string[] Reports, string Mode, string[] Groups)> controls = new()
    {
        [Id("LandingReplayTests.ArchivedAdaWindow")] =
            (["2014004008"], "Full Candle", ["SIMULATOR_ADA_WINDOW"]),
        [Id("MayVelesArchiveTests.FullCandleMatchesVeles", "2013681691")] =
            (["2013681691"], "Full Candle", ["SIMULATOR_VELES_MAY_ARCHIVE"]),
        [Id("MayVelesArchiveTests.FullCandleMatchesVeles", "2013681860")] =
            (["2013681860"], "Full Candle", ["SIMULATOR_VELES_MAY_ARCHIVE"]),
        [Id("TickDataVelesArchiveTests.Veles2012654587ReplaysPartialTakeFromBybitTicks")] =
            (["2012654587", "2014222720"], "Tick Data", ["SIMULATOR_VELES_TICK_DATA_ARCHIVE"]),
        [Id("TickDataVelesArchiveTests.Veles2014252380ReplaysAddAndTwoTakesToClose")] =
            (["2014252380"], "Tick Data", ["SIMULATOR_VELES_TICK_DATA_ARCHIVE", "SIMULATOR_VELES_TICK_CLOSED_ARCHIVE"]),
        [Id("FullCandlePartialVelesArchiveTests.Veles2013674506MatchesPartialExitsAndOpenPosition")] =
            (["2013674506"], "Full Candle", ["SIMULATOR_VELES_FULL_CANDLE_PARTIAL_ARCHIVE"]),
        [Id("FullCandlePartialVelesArchiveTests.Veles2013947762MatchesShortEntryAndTwoPartialTakes")] =
            (["2013947762"], "Full Candle", ["SIMULATOR_VELES_LINK_SHORT_ARCHIVE"]),
        [Id("FullCandleVelesMpuArchiveTests.Veles2013686512MatchesMpuAfterTwoFillsAndTakeAtOpen")] =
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
