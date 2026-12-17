using System.Globalization;
using Simulator.Core.Replay;

namespace Simulator.Core.Veles;

public static partial class VelesComparison
{
    private sealed record PlatformDeal(VelesJournalRow Raw, DateTimeOffset Entry, DateTimeOffset Exit, int Filled, ReplayDecimal? Net);
    private sealed record LocalDeal(DateTimeOffset Entry, DateTimeOffset? Exit, string? Reason, int Filled);
    private sealed record Difference(DateTimeOffset At, DateTimeOffset Entry, string Kind, string[] Fields,
        PlatformDeal? Veles, LocalDeal? Local);
    private sealed record Journal(Dictionary<string, object?> Fields, RoundingEvidence Rounding, double? Drawdown,
        Difference? Difference);

    private static Journal CompareJournal(IReadOnlyList<VelesJournalRow> rows, VelesLocalRun local, VelesComparisonOptions rules)
    {
        var platforms = new Dictionary<DateTimeOffset, PlatformDeal>();
        var missingFills = new List<DateTimeOffset>();
        var fullCandle = rules.Calculation == "Full Candle";
        foreach (var row in rows)
        {
            if (rules.LimitEntry && row.FirstFillMsk is null)
            {
                missingFills.Add(row.EntryMsk);
                continue;
            }

            var enter = (row.FirstFillMsk ?? row.EntryMsk).ToUniversalTime();
            if (fullCandle && rules.LimitEntry)
            {
                enter = enter.AddMinutes(1);
            }

            var exit = row.ExitMsk.ToUniversalTime();
            if (fullCandle && rules.ExitKind is "fixed" or "partial" && row.Reason == ExitCode.Tp)
            {
                exit = exit.AddMinutes(1);
            }

            var fills = int.Parse(row.Grid.Split('/', 2)[0], CultureInfo.InvariantCulture);
            var net = row.DisplayedNet is { } amount ? ReplayDecimal.FromText(amount) : (ReplayDecimal?)null;
            if (!platforms.TryAdd(enter, new(row, enter, exit, fills, net)))
            {
                throw new InvalidDataException($"Duplicate Veles entry timestamp: {enter:O}.");
            }
        }

        var deals = new Dictionary<DateTimeOffset, ClosedTrade>();
        foreach (var trade in local.Trades)
        {
            deals[Utc(trade.EntryMs)] = trade;
        }

        var shared = platforms.Keys.Intersect(deals.Keys).Order().ToArray();
        var pairs = new List<(ReplayDecimal, ReplayDecimal)>();
        var aligned = new List<object>(shared.Length);
        var matchingExits = 0;
        var matchingReasons = 0;
        var matchingRawReasons = 0;
        var matchingFills = 0;
        foreach (var entry in shared)
        {
            var a = platforms[entry];
            var b = deals[entry];
            var exit = Utc(b.ExitMs);
            var reason = NormalizedReason(a.Raw.Reason, b.Reason);
            var net = b.Net - b.Funding;
            if (a.Exit == exit)
            {
                matchingExits++;
            }

            if (a.Raw.Reason == reason)
            {
                matchingReasons++;
            }

            if (a.Raw.Reason == b.Reason)
            {
                matchingRawReasons++;
            }

            if (a.Filled == b.FilledOrders)
            {
                matchingFills++;
            }

            if (a.Exit == exit && a.Filled == b.FilledOrders && a.Net is { } amount)
            {
                pairs.Add((ReplayDecimal.FromDouble(net), amount));
            }

            aligned.Add(new
            {
                EntryUtc = entry,
                PlatformEntry = a.Raw.EntryMsk,
                PlatformEntryFill = a.Raw.FirstFillMsk,
                PlatformEntryNormalized = a.Entry,
                LocalEntry = entry,
                PlatformExit = a.Raw.ExitMsk,
                PlatformExitNormalized = a.Exit,
                PlatformExitAdjustmentSeconds = (a.Exit - a.Raw.ExitMsk).TotalSeconds,
                LocalExit = exit,
                ExitSecondsDelta = (exit - a.Exit).TotalSeconds,
                PlatformReason = a.Raw.Reason,
                LocalReason = b.Reason,
                LocalReasonNormalized = reason,
                PlatformGrid = a.Filled,
                LocalGrid = b.FilledOrders,
                PlatformNetRounded = a.Net?.ToDouble(),
                LocalNet = net,
            });
        }

        var onlyPlatform = platforms.Keys.Except(deals.Keys).Order().ToArray();
        var unmatchedLocal = deals.Keys.Except(platforms.Keys).Order().ToArray();
        var amounts = PlatformBalance(rows);
        var difference = FirstDifference(platforms, deals, local.Position, missingFills.Count != 0);
        return new(new()
        {
            ["platform_rows"] = rows.Count,
            ["local_rows"] = deals.Count,
            ["matching_entries"] = shared.Length,
            ["matching_exit_times"] = matchingExits,
            ["matching_exit_reasons"] = matchingReasons,
            ["matching_raw_exit_reasons"] = matchingRawReasons,
            ["matching_grid_fills"] = matchingFills,
            ["only_platform_entries"] = onlyPlatform,
            ["only_platform_entry_times"] = onlyPlatform.Select(time => new
            {
                PlatformEntry = platforms[time].Raw.EntryMsk,
                PlatformEntryFill = platforms[time].Raw.FirstFillMsk,
                PlatformEntryNormalized = time,
            }).ToArray(),
            ["only_local_entries"] = missingFills.Count != 0 ? [] : unmatchedLocal,
            ["local_entries_unverified"] = missingFills.Count != 0 ? unmatchedLocal : [],
            ["platform_entries_without_fill"] = missingFills.Order().ToArray(),
            ["displayed_platform_net_sum"] = amounts.Net,
            ["platform_closed_balance_drawdown_ui_usdt"] = amounts.Drawdown,
            ["rows"] = aligned,
        }, SelectRounding(pairs), amounts.Drawdown, difference);
    }

    private static (double? Net, double? Drawdown) PlatformBalance(IReadOnlyList<VelesJournalRow> rows)
    {
        if (rows.Any(row => row.DisplayedNet is null))
        {
            return (null, null);
        }

        ReplayDecimal balance = default, peak = default, max = default;
        foreach (var row in rows.OrderBy(r => r.ExitMsk).ThenBy(r => r.EntryMsk))
        {
            ReplayStatisticsCollector.Accumulate(ReplayDecimal.FromText(row.DisplayedNet!), ref balance, ref peak, ref max);
        }

        return (balance.ToDouble(), max.ToDouble());
    }

    private static string? NormalizedReason(string external, string? local) =>
        external == ExitCode.Stop && local is ExitCode.SignalStop or ExitCode.BreakEven ? ExitCode.Stop : local;

    private static Difference? FirstDifference(Dictionary<DateTimeOffset, PlatformDeal> platform,
        Dictionary<DateTimeOffset, ClosedTrade> local, OpenPosition? position, bool missingFills)
    {
        var candidates = new List<Difference>();
        foreach (var entry in platform.Keys.Union(local.Keys))
        {
            var a = platform.GetValueOrDefault(entry);
            var trade = local.GetValueOrDefault(entry);
            var b = position is { } open && Utc(open.EntryMs) == entry
                ? new(entry, null, null, open.FilledOrders)
                : trade is null ? (LocalDeal?)null : new(entry, Utc(trade.ExitMs), trade.Reason, trade.FilledOrders);

            if (a is null && missingFills)
            {
                continue;
            }

            if (a is null || b is null)
            {
                candidates.Add(new(entry, entry, "entry", ["entry"], a, b));
                continue;
            }
            var fields = new List<string>(3);
            if (a.Exit != b.Exit)
            {
                fields.Add("exit");
            }

            if (b.Exit is not null)
            {
                if (a.Raw.Reason != NormalizedReason(a.Raw.Reason, b.Reason))
                {
                    fields.Add("reason");
                }

                if (a.Filled != b.Filled)
                {
                    fields.Add("filled");
                }
            }
            if (fields.Count != 0)
            {
                candidates.Add(new(b.Exit is { } exit && exit < a.Exit ? exit : a.Exit, entry,
                    fields is ["filled"] ? "grid_count" : "exit", fields.ToArray(), a, b));
            }
        }
        return candidates.OrderBy(diff => diff.At).ThenBy(diff => diff.Kind == "entry").ThenBy(diff => diff.Entry).FirstOrDefault();
    }

    private static object WithTrace(Difference difference, VelesLocalRun run, Func<long, VelesLocalTrace?>? capture)
    {
        var stamp = difference.At.ToUnixTimeMilliseconds();
        VelesLocalTrace? trace = null;
        var status = stamp <= run.StartMs || stamp > run.EndMs ? "outside_local_period"
            : capture is null ? "needs_data" : (trace = capture(stamp)) is null ? "no_minute" : "captured";
        return new
        {
            difference.Kind,
            AtUtc = difference.At,
            EntryUtc = difference.Entry,
            difference.Fields,
            Veles = difference.Veles is { } external ? DescribeExternal(external) : null,
            Local = difference.Local is { } local ? DescribeLocal(local, difference.Veles?.Raw.Reason) : null,
            LocalTrace = trace,
            LocalTraceStatus = status,
        };
    }

    private static Dictionary<string, object?> DescribeExternal(PlatformDeal deal)
    {
        var fields = new Dictionary<string, object?>
        {
            ["entry_utc"] = deal.Raw.EntryMsk.ToUniversalTime(),
            ["exit_utc"] = deal.Raw.ExitMsk.ToUniversalTime(),
            ["exit_reason"] = deal.Raw.Reason,
            ["filled"] = deal.Filled,
        };
        if (deal.Raw.FirstFillMsk is { } fill)
        {
            fields["entry_fill_utc"] = fill.ToUniversalTime();
            fields["normalized_entry_utc"] = deal.Entry;
        }
        if (deal.Raw.ExitMsk != deal.Exit)
        {
            fields["normalized_exit_utc"] = deal.Exit;
        }

        return fields;
    }

    private static Dictionary<string, object?> DescribeLocal(LocalDeal deal, string? platformReason)
    {
        var fields = new Dictionary<string, object?>
        {
            ["entry_utc"] = deal.Entry, ["exit_utc"] = deal.Exit, ["exit_reason"] = deal.Reason, ["filled"] = deal.Filled,
        };
        if (platformReason is not null && NormalizedReason(platformReason, deal.Reason) is { } normalized
            && normalized != deal.Reason)
        {
            fields["normalized_exit_reason"] = normalized;
        }

        return fields;
    }
}
