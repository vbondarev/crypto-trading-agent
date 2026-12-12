using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;

namespace Simulator.Core;

public enum VelesRounding { Auto, HalfUp, Truncate }

public sealed record VelesComparisonOptions(string? Calculation = null, string? ExitKind = null, bool LimitEntry = false,
    VelesRounding BalanceRounding = VelesRounding.Auto, VelesRounding HeaderRounding = VelesRounding.Auto,
    VelesRounding MpuRounding = VelesRounding.Auto);

public sealed record VelesLocalRun(string Name, long StartMs, long EndMs, IReadOnlyList<ClosedTrade> Trades,
    OpenPosition? Position, double PlatformClosedNet, double PlatformHeaderNet, double OpenDealFees, double TradeMpu,
    double? MinuteCloseMpu, double EquityDrawdown, int StopExits, double EconomicNet, MinuteCloseMpuBasis? MpuBasis)
{
    public static VelesLocalRun FromReport(string name, ReplayReport report)
    {
        var statistics = report.Statistics;
        return new(name, report.StartMs, report.EndMs, report.Replay.Trades, report.Replay.Position, statistics.PlatformClosedNet,
            statistics.PlatformHeaderNet, statistics.OpenDealFees, statistics.TradeMpu, statistics.MinuteCloseMpu,
            statistics.EquityDrawdown, statistics.StopExits, statistics.EconomicNet, statistics.MinuteCloseBasis);
    }
}

public sealed record VelesComparisonResult(ClosedBalanceRounding BalanceRounding, IReadOnlyDictionary<string, object?> Fields);

public static partial class VelesComparison
{
    private sealed record RoundingEvidence(VelesRounding Requested, VelesRounding Selected, string Status, int ComparedClosedDeals,
        IReadOnlyDictionary<string, int> Matches)
    {
        internal object Projection() => new
        {
            Requested = Name(Requested), Selected = Name(Selected), Status, ComparedClosedDeals, Matches,
        };
    }

    public static VelesComparisonResult? Compare(IReadOnlyList<VelesLocalRun> runs, VelesSummary? summary,
        string? journalCsv, VelesComparisonOptions? options = null, Func<long, VelesLocalTrace?>? trace = null)
    {
        if (summary is null && journalCsv is null)
        {
            return null;
        }

        ArgumentNullException.ThrowIfNull(runs);
        if (runs.Count == 0)
        {
            throw new ArgumentException("Expected a local run for Veles comparison.", nameof(runs));
        }

        var rules = options ?? new();
        var last = runs[^1];
        var journal = journalCsv is null ? null : CompareJournal(VelesEvidence.ReadJournal(journalCsv), last, rules);
        var evidence = journal?.Rounding ?? SelectRounding([]);
        var balance = Resolve(rules.BalanceRounding, evidence, VelesRounding.Truncate);
        var balanceRounding = balance.Selected == VelesRounding.HalfUp ? ClosedBalanceRounding.HalfUp : ClosedBalanceRounding.Truncate;
        var fields = summary is null ? new Dictionary<string, object?>()
            : CompareSummary(summary, runs, balanceRounding, rules, evidence);
        if (journal is not null)
        {
            var metrics = ReplayStatisticsCollector.CalculateBalance(last.Trades, balanceRounding);
            var drawdown = journal.Drawdown;
            journal.Fields["local_closed_balance"] = new
            {
                ClosedBalanceDrawdownUsdt = metrics.DrawdownUsdt,
                ClosedBalanceDrawdownUiUsdt = metrics.DisplayDrawdownUsdt,
                ClosedNetUiUsdt = metrics.DisplayNetUsdt,
            };
            journal.Fields["closed_balance_drawdown_ui_delta_usdt"] = drawdown is { } amount
                ? Math.Round(metrics.DisplayDrawdownUsdt - amount, 2) : null;
            journal.Fields["note"] = "Counts use closed deals. Unmatched entries refer to the supplied CSV. " +
                "Limit entries use the first order fill. Full Candle fill minutes are compared at their closing boundary. " +
                "UI net values have cent precision. Entry and exit matching use normalized platform timestamps. " +
                "Veles STOP also matches local SIGNAL_STOP and BREAK_EVEN. " +
                "Drawdowns cover supplied deals ordered by close and then open. " +
                $"Local UI values use {Name(balance.Selected)} rounding per deal. " +
                "Grid totals do not identify individual fill times.";
            if (journal.Difference is { } difference)
            {
                journal.Fields["first_difference"] = WithTrace(difference, last, trace);
            }
            else
            {
                journal.Fields["first_difference"] = null;
            }

            fields["deals"] = journal.Fields;
        }
        fields["closed_balance_rounding"] = Name(balance.Selected);
        fields["closed_balance_rounding_selection"] = balance.Projection();
        return new(balanceRounding, new ReadOnlyDictionary<string, object?>(fields));
    }

    private static Dictionary<string, object?> CompareSummary(VelesSummary summary, IReadOnlyList<VelesLocalRun> runs,
        ClosedBalanceRounding balance, VelesComparisonOptions rules, RoundingEvidence evidence)
    {
        var platform = summary.PlatformResults;
        var last = runs[^1];
        var header = Resolve(rules.HeaderRounding, evidence, VelesRounding.HalfUp);
        var localHeader = ReplayDecimal.FromDouble(last.PlatformHeaderNet);
        if (header.Selected == VelesRounding.Truncate)
        {
            localHeader = localHeader.Quantize(-12, MidpointRounding.ToEven);
        }

        localHeader = ToCents(localHeader, header.Selected);
        var closedField = OptionalProperty(platform, "closed_net_usdt");
        var headerField = platform.TryGetProperty("header_net_usdt", out var rawHeader)
            ? rawHeader.ValueKind == JsonValueKind.Null ? (JsonElement?)null : rawHeader : closedField;
        var platformClosed = closedField is { } closed ? DecimalValue(closed) : (ReplayDecimal?)null;
        var fields = new Dictionary<string, object?>
        {
            ["reference_url"] = summary.Url,
            ["platform"] = platform,
            ["local"] = runs.Select(run => SummaryRow(run, balance)).ToArray(),
            ["header_net"] = headerField is { } value ? MoneyDelta(localHeader, DecimalValue(value), value)
                : new { Status = "NEEDS_DATA" },
            ["header_net_rounding"] = Name(header.Selected),
            ["header_net_rounding_selection"] = header.Projection(),
            ["closed_delta"] = last.Trades.Count - platform.GetProperty("closed_trades").GetInt32(),
            ["stop_delta"] = last.StopExits - platform.GetProperty("stop_exits").GetInt32(),
            ["platform_parity_proven"] = false,
        };
        if (platformClosed is { } net)
        {
            fields["net_delta"] = last.PlatformClosedNet - net.ToDouble();
        }

        if (OptionalProperty(platform, "mpu_usdt") is { } mpuField)
        {
            var mpu = DecimalValue(mpuField);
            var mpuRule = Resolve(rules.MpuRounding, evidence, VelesRounding.Truncate);
            var platformMpu = mpu with { Coefficient = System.Numerics.BigInteger.Abs(mpu.Coefficient) };
            fields["mpu_rounding"] = Name(mpuRule.Selected);
            fields["mpu_rounding_selection"] = mpuRule.Projection();
            if (last.MpuBasis is { } basis)
            {
                var loss = ReplayDecimal.FromText(basis.LossUsdt);
                var notional = ReplayDecimal.FromText(basis.PositionNotionalUsdt);
                var fraction = notional.Coefficient.IsZero ? default
                    : ReplayDecimal.Divide(loss, notional, 50).Quantize(-18, MidpointRounding.AwayFromZero);
                fields["minute_close_mpu"] = MoneyDelta(ToCents(ReplayDecimal.Multiply(fraction, notional, 50), mpuRule.Selected),
                    platformMpu);
            }
            else
            {
                fields["minute_close_mpu"] = new { Status = "NEEDS_DATA", VelesUsdt = platformMpu.ToDouble() };
            }
        }
        return fields;
    }

    private static object SummaryRow(VelesLocalRun run, ClosedBalanceRounding rounding)
    {
        var balance = ReplayStatisticsCollector.CalculateBalance(run.Trades, rounding);
        return new
        {
            run.Name,
            run.PlatformClosedNet,
            run.PlatformHeaderNet,
            OpenDealFeesUsdt = run.OpenDealFees,
            Mpu = run.TradeMpu,
            MinuteCloseMpuUsdt = run.MinuteCloseMpu,
            EquityDd = run.EquityDrawdown,
            ClosedBalanceDrawdownUsdt = balance.DrawdownUsdt,
            ClosedBalanceDrawdownUiUsdt = balance.DisplayDrawdownUsdt,
            Closed = run.Trades.Count,
            run.StopExits,
            OpenCount = run.Position is null ? 0 : 1,
            run.EconomicNet,
        };
    }

    private static object MoneyDelta(ReplayDecimal local, ReplayDecimal platform, object? reported = null) =>
        new { LocalUsdt = local.ToDouble(), VelesUsdt = reported ?? platform.ToDouble(), DeltaUsdt = (local - platform).ToDouble() };

    private static JsonElement? OptionalProperty(JsonElement platform, string field) =>
        platform.TryGetProperty(field, out var value) && value.ValueKind != JsonValueKind.Null ? value : null;

    private static ReplayDecimal DecimalValue(JsonElement value) => ReplayDecimal.FromText(
        value.ValueKind == JsonValueKind.String ? value.GetString()! : value.GetRawText());

    private static ReplayDecimal ToCents(ReplayDecimal amount, VelesRounding rounding) =>
        amount.Quantize(-2, rounding == VelesRounding.HalfUp ? MidpointRounding.AwayFromZero : MidpointRounding.ToZero);

    private static RoundingEvidence SelectRounding(IReadOnlyList<(ReplayDecimal Local, ReplayDecimal Observed)> pairs)
    {
        var half = 0;
        var truncate = 0;
        foreach (var (amount, observed) in pairs)
        {
            var cleaned = amount.Quantize(-12, MidpointRounding.ToEven);
            if (ToCents(cleaned, VelesRounding.HalfUp).CompareTo(observed) == 0)
            {
                half++;
            }

            if (ToCents(cleaned, VelesRounding.Truncate).CompareTo(observed) == 0)
            {
                truncate++;
            }
        }
        var counts = new Dictionary<string, int> { ["half_up"] = half, ["truncate"] = truncate };
        var consistentHalf = half == pairs.Count;
        var consistentTruncate = truncate == pairs.Count;
        var status = pairs.Count == 0 ? "no_comparable_net" : consistentHalf != consistentTruncate ? "confirmed"
            : consistentHalf ? "equivalent" : "unconfirmed";
        return new(VelesRounding.Auto, status == "confirmed" && consistentHalf ? VelesRounding.HalfUp : VelesRounding.Truncate,
            status, pairs.Count, counts);
    }

    private static RoundingEvidence Resolve(VelesRounding requested, RoundingEvidence evidence, VelesRounding fallback)
    {
        _ = Name(requested);
        return requested != VelesRounding.Auto
            ? evidence with { Requested = requested, Selected = requested, Status = "manual" }
            : evidence.Status == "confirmed" ? evidence : evidence with { Selected = fallback };
    }

    private static string Name(VelesRounding rounding) => rounding switch
    {
        VelesRounding.Auto => "auto",
        VelesRounding.HalfUp => "half_up",
        VelesRounding.Truncate => "truncate",
        _ => throw new ArgumentOutOfRangeException(nameof(rounding)),
    };

    private static DateTimeOffset Utc(long time) => DateTimeOffset.FromUnixTimeMilliseconds(time);
}
