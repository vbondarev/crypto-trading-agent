using System.Globalization;
using System.Text.Json;
using Simulator.Core.Replay;
using Simulator.Core.Veles;
using Xunit;

namespace Simulator.Core.Tests.Application;

public sealed partial class LandingReplayTests
{
    private static readonly TimeSpan Moscow = TimeSpan.FromHours(3);

    private static void VerifyVeles(string name, JsonElement fixture, ReplayReport report,
        List<GridEvent> events, List<MinuteCloseMpuBasis> basis)
    {
        var reference = fixture.GetProperty("veles");
        var id = Text(fixture, "id");
        var orders = events.Where(e => e.Kind is "fill" or "take" or "exit").ToLookup(e => e.SignalMs!.Value);
        if (name == ShortName)
        {
            Same(reference.GetProperty("closed_deals").GetInt32(), report.Replay.Trades.Count, id, "closed deals");
            var executions = Assert.Single(orders).ToArray();
            var observed = reference.GetProperty("veles_fills").EnumerateArray().ToArray();
            Same(observed.Length, executions.Length, id, "exchange orders");
            for (var i = 0; i < observed.Length; i++)
            {
                var row = observed[i];
                CompareOrder(executions[i], PlatformTime(row[0].GetString()!), row[1].GetString()!,
                    Decimal(row[2].GetString()!), Decimal(row[3].GetString()!),
                    $"{id}; {PreviousState(report, executions[i].TimeMs)}");
            }
            var trade = Assert.Single(report.Replay.Trades);
            var closedAt = $"{id} closed deal at {Utc(trade.ExitMs):O}; {PreviousState(report, trade.ExitMs)}";
            Same(Decimal(Text(reference, "net_deal_usdt")), Cents(trade.Net - trade.Funding), closedAt, "Net row");
            Same(Decimal(Text(reference, "mpu_deal_usdt")), Mpu(Assert.Single(basis)), closedAt, "MPU row");
            VerifySummary(id, Text(reference, "veles_url"), report, Decimal(Text(reference, "net_header_usdt")),
                Decimal(Text(reference, "mpu_header_usdt")), observedClosed: 1, stops: 0, localMpu: 3.41m);
            return;
        }

        var journal = reference.GetProperty("journal");
        var header = reference.GetProperty("header");
        var rows = journal.GetProperty("rows").EnumerateArray().OrderBy(r => PlatformTime(r[1].GetString()!)).ToArray();
        var firstByTime = events.Where(e => e is { Kind: "fill", Order: 0 }).ToDictionary(e => e.TimeMs);
        var actual = report.Replay.Trades.Select((trade, i) => (trade, Basis: basis[i]))
            .ToDictionary(item => firstByTime[item.trade.EntryMs].SignalMs!.Value);
        var cancellations = events.Where(e => e is { Kind: "limit", Decision: "pull_up" })
            .ToDictionary(e => e.SignalMs!.Value);
        Dictionary<(long Exit, long Signal), decimal> displayedNets = [];
        var matchedCancellations = 0;
        var matchedMpu = 0;
        var expectedExceptions = id == "2013964942" ? 2 : id == "2013965131" ? 1 : 0;
        var expectedStops = 0;
        var observedExceptions = 0;
        foreach (var row in rows)
        {
            var signal = PlatformTime(row[1].GetString()!);
            var exit = PlatformTime(row[2].GetString()!);
            var rowKey = $"{id} signal {Utc(signal):O}";
            var reason = row[0].GetString()!;
            if (reason == "ПОДТЯЖКА")
            {
                var expectedBoundary = exit + PreparedReplay.MinuteMs;
                Assert.True(cancellations.TryGetValue(signal, out var cancellation),
                    $"{rowKey}: missing cancellation at {Utc(exit):O}; {PreviousState(report, expectedBoundary)}");
                var observedMinute = cancellation!.BarStartMs!.Value;
                var cancellationAt = $"{rowKey}, cancellation Veles bar {Utc(exit):O}, C# bar {Utc(observedMinute):O}; " +
                    PreviousState(report, Math.Min(expectedBoundary, cancellation.TimeMs));
                Same(exit, observedMinute, cancellationAt, "cancellation minute");
                matchedCancellations++;
                continue;
            }

            Assert.True(actual.TryGetValue(signal, out var deal),
                $"{rowKey}: missing deal closed at {Utc(exit):O}; {PreviousState(report, exit)}");
            var trade = deal.trade!;
            var take = trade.Reason == "TP";
            var closedBoundary = reason == "ПРОФИТ" ? exit + PreparedReplay.MinuteMs : exit;
            var at = $"{rowKey}, closed deal Veles {Utc(exit):O}, C# {Utc(trade.ExitMs):O}; " +
                PreviousState(report, Math.Min(closedBoundary, trade.ExitMs));
            Same(reason, take ? "ПРОФИТ" : "СТОП-ЛОСС", at, "exit reason");
            if (reason == "СТОП-ЛОСС")
            {
                expectedStops++;
            }

            Same(exit, take ? trade.ExitMs - PreparedReplay.MinuteMs : trade.ExitMs, at, "exit time");
            if (trade.Side == "LONG")
            {
                Same(signal, trade.EntryMs, $"{rowKey}; {PreviousState(report, Math.Min(signal, trade.EntryMs))}", "market entry time");
            }

            Same(int.Parse(row[5].GetString()!.Split('/')[0], CultureInfo.InvariantCulture), trade.FilledOrders, at, "grid executions");
            Same(int.Parse(row[6].GetString()!, CultureInfo.InvariantCulture), orders[signal].Count(e => e.Kind == "take"), at, "take count");
            var observedNet = Decimal(row[3].GetString()!);
            Same(observedNet, Cents(trade.Net - trade.Funding), at, "Net row");
            displayedNets.Add((exit, signal), observedNet);
            CheckDisplayed(row[7].GetString()!, trade.EntryFee + trade.ExitFee, at, "fees");
            CheckDisplayed(row[8].GetString()!, orders[signal].Sum(e => e.Price!.Value * e.Quantity!.Value), at, "turnover");
            var mpu = row[4].GetString()!;
            if (mpu == "-")
            {
                continue;
            }

            matchedMpu++;
            var observed = Math.Abs(Decimal(mpu));
            var simulated = Mpu(deal.Basis);
            var exception = (id, signal) switch
            {
                ("2013964942", 1770784200000) => (2.16m, 2.15m),
                ("2013964942", 1786226400000) => (0.38m, 0.37m),
                ("2013965131", 1796466600000) => (1.31m, 1.30m),
                _ => ((decimal, decimal)?)null,
            };
            if (exception is { } known)
            {
                Same(known, (simulated, observed), at, "known MPU exception");
                observedExceptions++;
            }
            else
            {
                Same(observed, simulated, at, "MPU row");
            }
        }

        Same(expectedExceptions, observedExceptions, id, "approved MPU exceptions");
        Same(header.GetProperty("trade_mpu_numeric_count").GetInt32(), matchedMpu, id, "numeric MPU observations");
        Same(displayedNets.Count, actual.Count, id, "closed deals");
        Same(matchedCancellations, cancellations.Count, id, "cancellations");
        Same(rows.Length, journal.GetProperty("total").GetInt32(), id, "archived rows");

        foreach (var sample in reference.GetProperty("order_samples").EnumerateArray())
        {
            var dateTime = sample[0].GetString()!;
            var signal = PlatformTime(dateTime);
            var day = dateTime.Split(' ')[0];
            var executions = orders[signal].ToArray();
            Same(sample.GetArrayLength() - 1, executions.Length, id, "sample order count");
            for (var i = 1; i < sample.GetArrayLength(); i++)
            {
                var fields = sample[i].GetString()!.Split(',');
                CompareOrder(executions[i - 1], PlatformTime($"{day} {fields[0]}"), fields[1] == "M" ? "market" : "limit",
                    Decimal(fields[2]), Decimal(fields[3]),
                    $"{id} sample {dateTime}; {PreviousState(report, executions[i - 1].TimeMs)}");
            }
        }

        var displayedBalance = 0m;
        var peak = 0m;
        var drawdown = 0m;
        foreach (var row in displayedNets.OrderBy(pair => pair.Key))
        {
            displayedBalance += row.Value;
            peak = Math.Max(peak, displayedBalance);
            drawdown = Math.Max(drawdown, peak - displayedBalance);
        }
        Same(drawdown, Decimal(header.GetProperty("closed_balance_drawdown")[1].GetRawText()), id, "observed closed drawdown");
        Same(drawdown, Cents(ReplayStatisticsCollector.CalculateBalance(report.Replay.Trades,
            ClosedBalanceRounding.HalfUp).DisplayDrawdownUsdt), id, "local closed drawdown");
        VerifySummary(id, Text(journal, "url"), report, HeaderNumber(journal, false), HeaderNumber(journal, true),
            displayedNets.Count, expectedStops);
    }

    private static decimal HeaderNumber(JsonElement journal, bool mpu)
    {
        var text = journal.GetProperty("summary").EnumerateArray().Select(e => e.GetString()!)
            .First(line => mpu ? line.Contains(" USDT/") : line.Contains("paragraph: \"") && line.Contains(" USDT"));
        var start = text.IndexOf('"') + 1;
        var amount = Decimal(text[start..text.IndexOf(" USDT", start, StringComparison.Ordinal)]);
        return mpu ? Math.Abs(amount) : amount;
    }

    private static void VerifySummary(string id, string url, ReplayReport report, decimal net, decimal mpu,
        int observedClosed, int stops, decimal? localMpu = null)
    {
        var summary = new VelesSummary(url, JsonSerializer.SerializeToElement(new
        {
            closed_trades = observedClosed, stop_exits = stops, header_net_usdt = net, mpu_usdt = mpu,
        }));
        var fields = VelesComparison.Compare([VelesLocalRun.FromReport(id, report)], summary, null,
            new(HeaderRounding: VelesRounding.HalfUp, MpuRounding: VelesRounding.HalfUp))!.Fields;
        var result = JsonSerializer.SerializeToElement(fields);
        Same(0m, result.GetProperty("header_net").GetProperty("DeltaUsdt").GetDecimal(), id, "Net header delta");
        Same(0, result.GetProperty("closed_delta").GetInt32(), id, "closed count delta");
        Same(0, result.GetProperty("stop_delta").GetInt32(), id, "stop count delta");
        Same(localMpu ?? mpu, result.GetProperty("minute_close_mpu").GetProperty("LocalUsdt").GetDecimal(), id, "MPU header");
        if (localMpu is not null)
        {
            Same(3.40m, mpu, id, "approved MPU header exception");
        }
    }

    private static void CompareOrder(GridEvent execution, long time, string type, decimal price, decimal quantity, string where)
    {
        Same(time, execution.BarStartMs!.Value, where, "order minute");
        Same(type, execution.Kind switch
        {
            "fill" when execution.Decision == "market" => "market",
            "exit" => "market",
            _ => "limit",
        }, where, "order type");
        Same(price, Decimal(ReplayDecimal.FromDouble(execution.Price!.Value).Quantize(-10, MidpointRounding.ToEven).ToString()),
            where, "order price");
        Same(quantity, Decimal(ReplayDecimal.FromDouble(execution.Quantity!.Value).ToString()), where, "order quantity");
    }

    private static long PlatformTime(string time) => new DateTimeOffset(
        DateTime.ParseExact(time, "d.M.yyyy H:m", CultureInfo.InvariantCulture), Moscow).ToUnixTimeMilliseconds();

    private static decimal Mpu(MinuteCloseMpuBasis basis)
    {
        var cost = ReplayDecimal.FromText(basis.PositionNotionalUsdt);
        if (cost.Coefficient.IsZero)
        {
            return 0;
        }

        var loss = ReplayDecimal.FromText(basis.LossUsdt);
        var fraction = ReplayDecimal.Divide(loss, cost, 50).Quantize(-18, MidpointRounding.AwayFromZero);
        return Decimal(ReplayDecimal.Multiply(fraction, cost, 50).Quantize(-2, MidpointRounding.AwayFromZero).ToString());
    }

    private static decimal Cents(double value, MidpointRounding rule = MidpointRounding.AwayFromZero) =>
        Decimal(ReplayDecimal.FromDouble(value).Quantize(-12, MidpointRounding.ToEven).Quantize(-2, rule).ToString());

    private static void CheckDisplayed(string reference, double actual, string where, string field)
    {
        var observed = Decimal(reference);
        Assert.True(observed == Cents(actual) || observed == Cents(actual, MidpointRounding.ToZero),
            $"{where}: Veles {field} {observed}, C# {actual:R}.");
    }
}
