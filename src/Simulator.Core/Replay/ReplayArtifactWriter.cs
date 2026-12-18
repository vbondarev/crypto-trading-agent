using System.Globalization;
using System.Text;
using System.Text.Json;
using Simulator.Core.History;
using Simulator.Core.Signals;
using Simulator.Core.Veles;

namespace Simulator.Core.Replay;

public sealed record ReplayArtifactEvidence(JsonElement Configuration, string ConfigurationSha256,
    IReadOnlyDictionary<string, string> SourceSha256, IReadOnlyDictionary<string, string> InputsSha256,
    IReadOnlyList<string> Limitations);

public sealed record ReplayArtifactRun(string Name, SignalScheduleMode Schedule, ReplayReport Report, JsonElement EngineConfiguration,
    IReadOnlyDictionary<ReplaySignalStage, SignalStageCoverage> SignalCoverage, FundingCoverage FundingCoverage);

public static class ReplayArtifactWriter
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true,
    };

    public static IReadOnlyDictionary<string, byte[]> Encode(ReplayArtifactEvidence evidence, IReadOnlyList<ReplayArtifactRun> runs)
        => Encode(evidence, runs, null);

    public static IReadOnlyDictionary<string, byte[]> Encode(ReplayArtifactEvidence evidence, IReadOnlyList<ReplayArtifactRun> runs,
        VelesComparisonResult? comparison)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        ArgumentNullException.ThrowIfNull(runs);
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var results = new List<Dictionary<string, object?>>(runs.Count);
        foreach (var run in runs)
        {
            if (run.Name is not ("configured" or "legacy-control" or "synchronized"))
            {
                throw new ArgumentException($"Unsupported artifact run name: {run.Name}", nameof(runs));
            }

            var report = run.Report;
            files.Add(run.Name + "-trades.csv", Csv(TradeRows(report)));
            files.Add(run.Name + "-signals.json", JsonSerializer.SerializeToUtf8Bytes(report.EntrySignals));
            files.Add(run.Name + "-equity.csv", Csv(EquityRows(report)));
            if (report.TickTrace is { } tickTrace)
            {
                files.Add(run.Name + "-tick-events.json", JsonSerializer.SerializeToUtf8Bytes(tickTrace, Json));
            }

            results.Add(Summary(run, comparison?.BalanceRounding));
        }

        files.Add("results.json", JsonSerializer.SerializeToUtf8Bytes(new
        {
            Status = "DRAFT / NO_TRADE_READY",
            Config = evidence.Configuration,
            ConfigSha256 = evidence.ConfigurationSha256,
            evidence.SourceSha256,
            evidence.InputsSha256,
            Results = results,
            Comparison = comparison?.Fields,
            evidence.Limitations,
        }, Json));
        return files;
    }

    public static void Write(string directory, ReplayArtifactEvidence evidence, IReadOnlyList<ReplayArtifactRun> runs)
        => Write(directory, evidence, runs, null);

    public static void Write(string directory, ReplayArtifactEvidence evidence, IReadOnlyList<ReplayArtifactRun> runs,
        VelesComparisonResult? comparison)
    {
        var artifacts = Encode(evidence, runs, comparison);
        Directory.CreateDirectory(directory);
        foreach (var (name, bytes) in artifacts)
        {
            File.WriteAllBytes(Path.Combine(directory, name), bytes);
        }
    }

    private static IEnumerable<Dictionary<string, object?>> TradeRows(ReplayReport report)
    {
        for (var i = 0; i < report.Replay.Trades.Count; i++)
        {
            var trade = report.Replay.Trades[i];
            var statistics = report.Trades[i];
            var row = new Dictionary<string, object?>
            {
                ["entry_utc"] = Iso(trade.EntryMs),
                ["exit_utc"] = Iso(trade.ExitMs),
                ["duration_hours"] = (trade.ExitMs - trade.EntryMs) / 3_600_000.0,
                ["filled"] = trade.FilledOrders,
                ["average_entry"] = trade.EntryPrice,
                ["exit_price"] = trade.ExitPrice,
                ["quantity"] = trade.Quantity,
                ["notional"] = statistics.Notional,
                ["price_pnl"] = trade.PricePnl,
                ["fees"] = statistics.Fees,
                ["funding"] = trade.Funding,
                ["net"] = trade.Net,
                ["mpu"] = -statistics.TradeMpu,
                ["exit_reason"] = trade.Reason,
            };
            if (report.Options.Exit == "partial")
            {
                row["exit_fills"] = trade.ExitLegs.Select(Leg).ToArray();
            }

            yield return row;
        }
    }

    private static IEnumerable<Dictionary<string, object?>> EquityRows(ReplayReport report)
    {
        foreach (var minute in report.EquityCurve)
        {
            yield return new()
            {
                ["utc"] = Iso(minute.TimeMs),
                ["realized"] = minute.Realized,
                ["open_net"] = minute.OpenNet,
                ["total_net"] = minute.TotalNet,
                ["budget"] = minute.Budget,
            };
        }
    }

    private static Dictionary<string, object?> Summary(ReplayArtifactRun run, ClosedBalanceRounding? rounding)
    {
        var report = run.Report;
        var replay = report.Replay;
        var stat = report.Statistics;
        var options = report.Options;
        var fields = new Dictionary<string, object?>
        {
            ["start"] = Iso(report.StartMs),
            ["end"] = Iso(report.EndMs),
            ["days"] = (report.EndMs - report.StartMs) / 86_400_000.0,
            ["config"] = run.EngineConfiguration,
            ["closed"] = replay.Trades.Count,
            ["open_count"] = replay.Position is null ? 0 : 1,
            ["realized_net"] = replay.Realized,
            ["open_net"] = replay.Position?.Net ?? 0,
            ["total_net"] = replay.TotalNet,
            ["mpu"] = stat.TradeMpu,
            ["net_floating_mpu"] = stat.NetMarkMpu,
            ["equity_dd"] = stat.EquityDrawdown,
            ["minute_close_mpu_usdt"] = stat.MinuteCloseMpu,
            ["stop_exits"] = stat.StopExits,
            ["wins"] = stat.Wins,
            ["fees"] = replay.Fees,
            ["funding"] = replay.Funding,
            ["max_notional"] = stat.MaxNotional,
            ["budget_final"] = replay.FinalBudget,
            ["raw_entry_signals"] = stat.RawEntrySignals,
            ["missed"] = replay.Missed,
            ["rejected"] = replay.RejectedOrders.Select(order => new { T = Iso(order.TimeMs), order.Order, order.Quantity }).ToArray(),
            ["occupied_pct"] = stat.OccupiedPercent,
            ["max_losing_streak"] = stat.MaxLosingStreak,
            ["max_hours"] = stat.MaxHours,
            ["same_bar_reentries_blocked"] = replay.SameBarReentriesBlocked,
            ["open_position"] = OpenPosition(report),
        };
        if (stat.MinuteCloseBasis is { } basis)
        {
            fields["minute_close_mpu_basis"] = basis;
        }

        if (stat.VelesOpenMpu is { } velesOpenMpu)
        {
            fields["veles_tick_open_mpu"] = velesOpenMpu;
        }

        var rejectionReasons = new List<string>();
        if (replay.RejectedOrders.Count != 0)
        {
            rejectionReasons.Add("entry_grid_order_rejected");
        }

        if (replay.RejectedAdds.Count != 0)
        {
            rejectionReasons.Add("signal_add_order_rejected");
        }

        if (replay.RejectedTakeLevels != 0)
        {
            rejectionReasons.Add("partial_take_order_rejected");
        }

        fields["order_rejections_observed"] = rejectionReasons.Count != 0;

        if (options.Grid?.Mode == GridCode.Signal)
        {
            fields["rejected_adds"] = replay.RejectedAdds.Select((order, i) => RejectedAdd(report, order, i)).ToArray();
        }

        if (options.NextOpen)
        {
            fields["next_open_deferrals"] = replay.DeferredActions.Select(action => new { T = Iso(action.TimeMs), action.Action }).ToArray();
        }

        if (options.FirstOrderOffset != 0)
        {
            fields["pending_entry"] = replay.Pending is { } p ? new
            {
                SignalUtc = Iso(p.SignalMs), ReferencePrice = p.Reference, p.LimitPrice, p.Quantity, p.PullUpPrice,
            } : null;
            fields["signal_exit_cancellations"] = replay.SignalExitCancellations.Select(item => new
            {
                T = Iso(item.TimeMs), EntrySignalUtc = Iso(item.SignalMs), Reason = "signal_take_profit",
            }).ToArray();
            fields["pull_up_cancellations"] = replay.PullUpCancellations;
            fields["ambiguous_limit_entries"] = replay.AmbiguousLimitEntries;
        }
        if (options.Exit is not ("fixed" or "partial" or "reference"))
        {
            fields["blocked_take_profit_signals"] = replay.BlockedTakeSignals;
            fields["stop_exits_after_blocked_take_profit"] = replay.StopsAfterBlockedTake;
        }
        if (options.SignalStop is not null)
        {
            fields["signal_stop_exits"] = replay.SignalStopExits;
        }

        if (options.Exit == "partial")
        {
            fields["partial_tp_fills"] = replay.PartialTakeFills;
            fields["rejected_take_levels"] = replay.RejectedTakeLevels;
            fields["break_even_exits"] = replay.BreakEvenExits;
        }

        fields["signal_coverage"] = run.SignalCoverage.ToDictionary(
            pair => pair.Key.ToString().ToLowerInvariant(), pair => pair.Value, StringComparer.Ordinal);
        fields["funding_coverage"] = Funding(run.FundingCoverage);
        if (rejectionReasons.Count != 0)
        {
            fields["order_execution_assessment"] = new { Status = "REJECTED", Reasons = rejectionReasons };
        }

        fields["platform_closed_net"] = stat.PlatformClosedNet;
        fields["open_deal_fees_usdt"] = stat.OpenDealFees;
        fields["platform_header_net"] = stat.PlatformHeaderNet;
        fields["service_fee"] = stat.ServiceFee;
        fields["economic_net"] = stat.EconomicNet;
        fields["profit_factor"] = stat.ProfitFactor;
        fields["schedule"] = run.Schedule switch
        {
            SignalScheduleMode.UnionCloses => "union_closes",
            SignalScheduleMode.LegacyTriggerOnly => "legacy_trigger_only",
            SignalScheduleMode.PerGroup => "per_group",
            _ => throw new ArgumentOutOfRangeException(nameof(run)),
        };
        var balance = rounding is { } mode ? ReplayStatisticsCollector.CalculateBalance(replay.Trades, mode) : stat.ClosedBalance;
        fields["closed_balance_drawdown_usdt"] = balance.DrawdownUsdt;
        fields["closed_balance_drawdown_ui_usdt"] = balance.DisplayDrawdownUsdt;
        fields["closed_net_ui_usdt"] = balance.DisplayNetUsdt;
        fields["name"] = run.Name;
        return fields;
    }

    private static object RejectedAdd(ReplayReport report, SignalAddRejection order, int index)
    {
        var failed = new List<string>(2);
        if (order.QuantityBelowMinimum)
        {
            failed.Add("quantity");
        }

        if (order.NotionalBelowMinimum)
        {
            failed.Add("notional");
        }

        return new
        {
            T = Iso(order.TimeMs), order.Order, ThresholdPrice = order.Threshold, order.Price, order.Quantity, order.Notional,
            MinQty = report.Instrument.MinimumQuantity, MinNotional = report.Instrument.MinimumNotional,
            MinimumsFailed = failed,
            Protection = new
            {
                report.RejectedAddProtections[index].OrdinaryStop,
                report.RejectedAddProtections[index].BreakEven,
                SignalStopConfigured = report.Options.SignalStop is not null,
            },
        };
    }

    private static object Funding(FundingCoverage coverage) => coverage.Expected is null
        ? new { coverage.Status, coverage.Observed }
        : new { coverage.Status, coverage.Observed, coverage.Expected, coverage.Missing, coverage.OffCadence };

    private static Dictionary<string, object?>? OpenPosition(ReplayReport report)
    {
        if (report.Replay.Position is not { } position)
        {
            return null;
        }

        var row = new Dictionary<string, object?>
        {
            ["entry_utc"] = Iso(position.EntryMs), ["filled"] = position.FilledOrders,
            ["average_entry"] = position.EntryPrice, ["quantity"] = position.Quantity, ["net"] = position.Net,
            ["days"] = (report.EndMs - position.EntryMs) / 86_400_000.0, ["mpu"] = report.Statistics.OpenTradeMpu,
        };
        if (report.Options.Exit == "partial")
        {
            row["realized_partial_net"] = position.RealizedPartialNet;
            row["exit_fills"] = position.ExitLegs.Select(Leg).ToArray();
            row["break_even_price"] = position.BreakEvenPrice;
            row["averaging_cancelled"] = position.AveragingCancelled;
        }
        return row;
    }

    private static Dictionary<string, object?> Leg(ExitLeg leg)
    {
        var row = new Dictionary<string, object?>
        {
            ["utc"] = Iso(leg.TimeMs), ["reason"] = leg.Reason, ["price"] = leg.Price,
            ["quantity"] = leg.Quantity, ["notional"] = leg.Cost, ["price_pnl"] = leg.PricePnl,
            ["fees"] = leg.EntryFee + leg.ExitFee, ["funding"] = leg.Funding, ["net"] = leg.Net,
        };
        if (leg.TradeTickTimeSeconds is { } tickTime)
        {
            row["trade_tick_time_seconds"] = tickTime;
        }

        return row;
    }

    private static string Iso(long time) => DateTimeOffset.FromUnixTimeMilliseconds(time)
        .ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture);

    private static byte[] Csv(IEnumerable<Dictionary<string, object?>> rows)
    {
        using var e = rows.GetEnumerator();
        if (!e.MoveNext())
        {
            return [];
        }

        var text = new StringBuilder();
        text.AppendJoin(',', e.Current.Keys).Append("\r\n");
        do
        {
            text.AppendJoin(',', e.Current.Values.Select(value => Quote(FormatValue(value)))).Append("\r\n");
        } while (e.MoveNext());
        return Encoding.UTF8.GetBytes(text.ToString());
    }

    private static string Quote(string value) => value.AsSpan().IndexOfAny(",\"\r\n".AsSpan()) < 0
        ? value : "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    private static string FormatValue(object? value) => value switch
    {
        Dictionary<string, object?>[] legs => "[" + string.Join(", ", legs.Select(FormatLeg)) + "]",
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => value?.ToString() ?? "",
    };

    // The pinned CSV writer renders a list of dictionaries for partial fills.
    private static string FormatLeg(Dictionary<string, object?> leg) =>
        "{" + string.Join(", ", leg.Select(pair => $"'{pair.Key}': " +
            (pair.Value is string text ? $"'{text}'" : FormatValue(pair.Value)))) + "}";
}
