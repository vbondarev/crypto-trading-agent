using System.Globalization;
using System.Text.Json;
using Simulator.Core.Indicators;
using Simulator.Core.Replay;
using Simulator.Core.Signals;
using Simulator.Core.Tests.Fixtures;
using Simulator.Core.Veles;
using Xunit;

namespace Simulator.Core.Tests.Application;

public sealed partial class LandingReplayTests
{
    private const string ShortName = "ADAUSDT-19M";
    private const string AnnualManifestSha256 = "e5c15863319c46534f0958bfdd4e9a7853c0bab9762d701b6b77aa5964b83dce";
    private const decimal MoneyTolerance = 0.000000001m;
    private static string? Annual => Environment.GetEnvironmentVariable("SIMULATOR_LANDING_ANNUAL");
    private static string? Market => Environment.GetEnvironmentVariable("SIMULATOR_LANDING_MARKET");
    public static bool RunAnnual => !string.IsNullOrWhiteSpace(Annual)
        || Environment.GetEnvironmentVariable("SIMULATOR_LANDING_REQUIRED") == "1";

    [Fact]
    public void SyntheticGridWindow() => Run(TestFixtures.DirectoryFor("Landing"), ShortName, synthetic: true);

    private static string? AdaWindow => Environment.GetEnvironmentVariable("SIMULATOR_ADA_WINDOW");
    public static bool HasAdaWindow => !string.IsNullOrWhiteSpace(AdaWindow);

    [Fact(SkipUnless = nameof(HasAdaWindow), Skip = "NEEDS_DATA: SIMULATOR_ADA_WINDOW")]
    [Trait("Profile", "Archive")]
    public void ArchivedAdaWindow() => Run(AdaWindow!, ShortName);

    [Theory(SkipUnless = nameof(RunAnnual), Skip = "NEEDS_DATA: SIMULATOR_LANDING_ANNUAL")]
    [InlineData("ADAUSDT-LONG")]
    [InlineData("ADAUSDT-SHORT")]
    [InlineData("SUIUSDT-LONG")]
    [InlineData("SUIUSDT-SHORT")]
    [Trait("Profile", "Archive")]
    public void AnnualFullCandle(string name)
    {
        Assert.False(string.IsNullOrWhiteSpace(Annual) || string.IsNullOrWhiteSpace(Market),
            "NEEDS_DATA: set SIMULATOR_LANDING_ANNUAL and SIMULATOR_LANDING_MARKET.");
        VerifyManifest(Path.Combine(Annual!, "manifest.json"), AnnualManifestSha256);
        Run(Annual!, name);
    }

    private static void Run(string directory, string name, bool synthetic = false)
    {
        var shortCase = name == ShortName;
        var fixture = ReadFixture(directory, name + ".json");
        var expected = fixture.GetProperty("expected");
        var config = fixture.GetProperty("config");
        var period = config.GetProperty("period");
        var start = period.GetProperty("start_ms").GetInt64();
        var end = period.GetProperty("end_ms").GetInt64();
        var symbol = config.GetProperty("market").GetProperty("symbol").GetString()!;
        var path = shortCase ? Path.Combine(directory, "history.json") : Path.Combine(Market!, symbol, "manifest.json");
        if (shortCase)
        {
            ReadFixture(directory, "history.json");
        }
        else
        {
            VerifyManifest(path, fixture.GetProperty("source").GetProperty("marketManifest").GetString()!);
        }

        var history = LoadHistory(path);
        Assert.Equal(symbol, history.Instrument.GetProperty("symbol").GetString());
        var dataset = new ReplayDataset(history.Data, start, end);
        var (options, strategy) = Configuration(config);
        var schedule = dataset.Schedule(new(name, start, end, options, strategy));
        var input = schedule.PrepareReplay(dataset);
        var anticipated = expected.GetProperty("signals").EnumerateArray().Select(e => e.GetInt64()).ToArray();
        SameSeries(anticipated, schedule.Stages[ReplaySignalStage.Entry].Events, $"{name} entry signal");
        foreach (var (stage, scheduleStage) in schedule.Stages)
        {
            if (stage != ReplaySignalStage.Entry)
            {
                Same(0, scheduleStage.Events.Count, name, $"{stage} action signals");
            }
        }

        List<MinuteCloseMpuBasis> minuteMpu = [];
        var report = ReplayEngine.RunReportWithClosedMpu(input, new(), minuteMpu.Add);
        List<GridEvent> events = [];
        var trace = ReplayEngine.RunSeries(input, e =>
        {
            if (e.Kind is "fill" or "exit" or "take" || e is { Kind: "limit", Decision: "pull_up" })
            {
                events.Add(e);
            }
        });
        Assert.Equivalent(report.Replay.Trades, trace.Trades, strict: true);
        Assert.Equivalent(report.Replay.Position, trace.Position, strict: true);
        Assert.Equal(report.Replay.Pending, trace.Pending);
        Assert.Equal(report.Replay.DeferredActions, trace.DeferredActions);
        VerifyExpected(name, expected, report, events, minuteMpu, history.Data.Instrument);
        if (!synthetic)
        {
            VerifyVeles(name, fixture, report, events, minuteMpu);
        }
    }

    private static void VerifyManifest(string path, string sha256)
    {
        Assert.True(File.Exists(path), $"NEEDS_DATA: {path}");
        try { VelesEvidence.ReadVerified(path, sha256); }
        catch (InvalidDataException e) { throw new InvalidDataException($"UNVERIFIED: {e.Message}", e); }
    }

    private static JsonElement ReadFixture(string directory, string file)
    {
        var path = Path.Combine(directory, file);
        var manifest = Path.Combine(directory, "manifest.json");
        Assert.True(File.Exists(manifest), $"NEEDS_DATA: {manifest}");
        Assert.True(File.Exists(path), $"NEEDS_DATA: {path}");
        try { return TestFixtures.Read(directory, file); }
        catch (Xunit.Sdk.TrueException e) { throw new InvalidDataException($"UNVERIFIED: {e.Message}", e); }
    }

    private static LoadedReplayHistory LoadHistory(string path)
    {
        try { return new HistoricalReplayManifest(path).Load(); }
        catch (IOException e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new InvalidDataException($"NEEDS_DATA: {e.Message}", e);
        }
        catch (InvalidDataException e)
        {
            throw new InvalidDataException($"UNVERIFIED: {e.Message}", e);
        }
    }

    private static (ReplayOptions Engine, SignalStrategy Strategy) Configuration(JsonElement config)
    {
        var engine = config.GetProperty("engine");
        var groups = config.GetProperty("strategy").GetProperty("entry_groups");
        var condition = groups[0][0];
        var operand = condition.GetProperty("right");
        var interval = condition.GetProperty("left").GetProperty("tf").GetInt32();
        var close = new SignalOperand(new(ClosedValueKind.Candle, interval));
        var band = new SignalOperand(ClosedIndicatorSpec.ForResearch(Text(operand, "name"), interval,
            new Dictionary<string, object?> { ["period"] = operand.GetProperty("period").GetInt32(), ["k"] = Number(operand, "k") }));
        var filter = new SignalCondition(close, Text(condition, "operator") switch
        {
            "lt" => SignalOperator.LessThan,
            "gt" => SignalOperator.GreaterThan,
            _ => throw new InvalidDataException("Unknown archived condition."),
        }, band);
        var strategy = new SignalStrategy(SignalScheduleMode.UnionCloses, new([[filter]]));
        if (config.GetProperty("strategy").TryGetProperty("exit_groups", out var exit))
        {
            var constant = exit[0][0].GetProperty("right");
            strategy = strategy with { Exit = new([[new(close, SignalOperator.LessThan,
                new(new(ClosedValueKind.Constant) { Constant = Number(constant, "value") }))]]) };
        }
        var grid = new GridOptions(
            engine.GetProperty("offsets").Deserialize<double[]>()!, engine.GetProperty("weights").Deserialize<double[]>()!,
            Text(engine, "mode"), MaxRestingLimits: engine.GetProperty("max_resting_limits").GetInt32(),
            PullUp: Optional(engine, "pull_up"),
            AllowEntryOnExitBar: engine.GetProperty("allow_entry_on_exit_bar").GetBoolean());
        var options = new ReplayOptions(Number(engine, "deposit_usdt"), Number(engine, "leverage"), Number(engine, "maker_fee"),
            Number(engine, "taker_fee"), Optional(engine, "pnl") ?? 0, Text(config.GetProperty("execution"), "veles_calculation"),
            engine.GetProperty("side").GetInt32() == 1 ? "LONG" : "SHORT", Text(engine, "exit"),
            engine.GetProperty("next_open").GetBoolean(), Number(engine, "first_order_offset"), Optional(engine, "stop"),
            Number(engine, "reinvest"), Number(engine, "slippage"))
        {
            Grid = grid,
            StopBasis = Text(engine, "stop_basis"),
        };
        if (engine.TryGetProperty("take_profits", out var takes))
        {
            var protection = engine.GetProperty("break_even");
            options = options with { PartialExit = new(takes.EnumerateArray()
                .Select(t => new TakeProfitLevel(Number(t, "offset"), Number(t, "share"))).ToArray(),
                new(Text(protection, "basis"), Number(protection, "offset"))) };
        }
        return (options, strategy);
    }

    private static void VerifyExpected(string name, JsonElement expected, ReplayReport report, List<GridEvent> events,
        IReadOnlyList<MinuteCloseMpuBasis>? basis, InstrumentRules instrument)
    {
        var trades = expected.GetProperty("trades").EnumerateArray().ToArray();
        var actual = report.Replay.Trades;
        var executions = expected.GetProperty("executions").EnumerateArray().ToArray();
        VerifyExecutions(name, executions, events, report, instrument);
        if (name == "ADAUSDT-LONG")
        {
            VerifyMixedMinuteOrder(executions, events, report, instrument);
        }
        // Compare by sequence, reporting the first differing timestamp instead of only a trade count.
        for (var i = 0; i < Math.Min(trades.Length, actual.Count); i++)
        {
            var oracle = trades[i];
            var trade = actual[i];
            var signal = oracle.GetProperty("signal_ms").GetInt64();
            var entry = Epoch(oracle, "entry_utc");
            var closing = Epoch(oracle, "exit_utc");
            var key = $"{name}, signal {Utc(signal):O}, deal {i + 1}";
            Same(entry, trade.EntryMs, $"{key}; {PreviousState(report, Math.Min(entry, trade.EntryMs))}", "entry");
            var at = $"{key}, close expected {Utc(closing):O}, C# {Utc(trade.ExitMs):O}; " +
                PreviousState(report, Math.Min(closing, trade.ExitMs));
            Same(closing, trade.ExitMs, at, "exit");
            Same(report.Options.Side, trade.Side, at, "side");
            Same(Text(oracle, "exit_reason"), trade.Reason, at, "reason");
            Same(oracle.GetProperty("filled").GetInt32(), trade.FilledOrders, at, "number of fills");
            Near(Number(oracle, "net"), trade.Net, at, "net");
            Near(Number(oracle, "fees"), trade.EntryFee + trade.ExitFee, at, "fees");
            Near(Number(oracle, "funding"), trade.Funding, at, "funding");
            Near(Number(oracle, "price_pnl"), trade.PricePnl, at, "price PnL");
            if (basis is not null)
            {
                VerifyBasis(oracle.GetProperty("minute_close_mpu_basis"), basis[i], at);
            }
        }
        Same(trades.Length, actual.Count, name, "closed deals");
        var summary = expected.GetProperty("result");
        if (basis is not null)
        {
            VerifyBasis(summary.GetProperty("minute_close_mpu_basis"), report.Statistics.MinuteCloseBasis!, name);
        }

        Near(Number(summary, "platform_header_net"), report.Statistics.PlatformHeaderNet, name, "header net");
        Near(Number(summary, "equity_dd"), report.Statistics.EquityDrawdown, name, "equity drawdown");
        Near(Number(summary, "closed_balance_drawdown_usdt"), report.Statistics.ClosedBalance.DrawdownUsdt, name, "closed drawdown");
        Near(Number(summary, "fees"), report.Replay.Fees, name, "total fees");
        Near(Number(summary, "funding"), report.Replay.Funding, name, "total funding");
        Near(Number(summary, "total_net"), report.Replay.TotalNet, name, "total net");
        var curve = expected.GetProperty("curve").EnumerateArray().ToArray();
        Same(curve.Length, report.EquityCurve.Count, name, "equity points");
        for (var i = 0; i < curve.Length; i++)
        {
            var point = report.EquityCurve[i];
            var at = $"{name} equity {Utc(point.TimeMs):O}";
            Same(Epoch(curve[i], "utc"), point.TimeMs, at, "timestamp");
            Near(Number(curve[i], "realized"), point.Realized, at, "realized");
            Near(Number(curve[i], "open_net"), point.OpenNet, at, "open net");
            Near(Number(curve[i], "total_net"), point.TotalNet, at, "total net");
            Near(Number(curve[i], "budget"), point.Budget, at, "budget");
        }
        var position = summary.GetProperty("open_position");
        Same(position.ValueKind == JsonValueKind.Null, report.Replay.Position is null, name, "no open position");
        if (report.Replay.Position is { } open)
        {
            Same(Epoch(position, "entry_utc"), open.EntryMs, name, "open position entry");
            Near(Number(position, "average_entry"), open.EntryPrice, name, "open average entry");
            Near(Number(position, "quantity"), open.Quantity, name, "open quantity");
            Near(Number(position, "net"), open.Net, name, "open net");
        }
        var pendingExpected = summary.TryGetProperty("pending_entry", out var pending) && pending.ValueKind != JsonValueKind.Null;
        Same(pendingExpected, report.Replay.Pending is not null, name, "pending entry");
        if (report.Replay.Pending is { } order)
        {
            Same(Epoch(pending, "signal_utc"), order.SignalMs, name, "pending signal");
            Near(Number(pending, "reference_price"), order.Reference, name, "pending reference");
            Near(Number(pending, "limit_price"), order.LimitPrice, name, "pending price");
            Near(Number(pending, "quantity"), order.Quantity, name, "pending quantity");
            Same(Optional(pending, "pull_up_price"), order.PullUpPrice, name, "pending pull-up");
        }
        var deferrals = summary.GetProperty("next_open_deferrals").EnumerateArray()
            .Select(e => (Epoch(e, "t"), Text(e, "action"))).ToArray();
        SameSeries(deferrals, report.Replay.DeferredActions.Select(e => (e.TimeMs, e.Action)).ToArray(), name + " deferred actions");
    }

    private static void VerifyExecutions(string name, JsonElement[] expected, IReadOnlyList<GridEvent> actual,
        ReplayReport report, InstrumentRules instrument)
    {
        var length = Math.Min(expected.Length, actual.Count);
        for (var i = 0; i < length; i++)
        {
            var oracle = expected[i];
            var observed = actual[i];
            var time = oracle.GetProperty("time").GetInt64();
            var kind = observed.Kind == "take" ? "TP" : observed.Decision!;
            var phase = observed.Kind switch { "take" => observed.Decision, "exit" => "range", _ => null };
            var at = $"{name}, execution {i + 1}, expected {Utc(time):O}, C# {Utc(observed.TimeMs):O}; " +
                PreviousState(report, Math.Min(time, observed.TimeMs));
            Same(Text(oracle, "kind"), kind, at, "execution order and type");
            Same(time, observed.TimeMs, at, "execution time");
            Same(oracle.GetProperty("minute").GetInt64(), observed.BarStartMs!.Value, at, "bar minute");
            Same(oracle.GetProperty("signal").GetInt64(), observed.SignalMs!.Value, at, "signal identity");
            Same(oracle.GetProperty("phase").GetString(), phase, at, "phase");
            if (kind == "pull_up")
            {
                continue;
            }

            Price(Number(oracle, "price"), observed.Price!.Value, instrument.PriceTick, at, "execution price");
            Same(Lots(Number(oracle, "quantity"), instrument.QuantityStep, at, "expected"),
                Lots(observed.Quantity!.Value, instrument.QuantityStep, at, "C#"), at, "execution quantity");
        }
        if (expected.Length != actual.Count)
        {
            var missing = length < expected.Length ? expected[length].GetRawText() : actual[length].ToString();
            var time = length < expected.Length ? expected[length].GetProperty("time").GetInt64() : actual[length].TimeMs;
            Same(expected.Length, actual.Count, $"{name}, {Utc(time):O}, {missing}; {PreviousState(report, time)}", "execution count");
        }
    }

    private static void VerifyMixedMinuteOrder(JsonElement[] expected, List<GridEvent> events, ReplayReport report,
        InstrumentRules instrument)
    {
        var exits = events.Where(e => e.Kind is "exit" or "take").Select(e => e.BarStartMs).ToHashSet();
        var index = events.FindIndex(e => e.Kind == "fill" && exits.Contains(e.BarStartMs));
        Assert.True(index >= 0, "The annual fixture must contain a mixed entry and exit minute.");
        var tape = events.ToArray();
        var exitIndex = Array.FindIndex(tape, e => e.BarStartMs == tape[index].BarStartMs && e.Kind is "exit" or "take");
        (tape[index], tape[exitIndex]) = (tape[exitIndex], tape[index]);
        var error = Assert.Throws<Xunit.Sdk.TrueException>(() =>
            VerifyExecutions("ADAUSDT-LONG reordered minute", expected, tape, report, instrument));
        Assert.Contains("execution order and type", error.Message);
    }

    private static void VerifyBasis(JsonElement expected, MinuteCloseMpuBasis actual, string where)
    {
        Same(Decimal(Text(expected, "loss_usdt")), Decimal(actual.LossUsdt), where, "MPU loss");
        Same(Decimal(Text(expected, "position_notional_usdt")), Decimal(actual.PositionNotionalUsdt), where, "MPU notional");
    }

    private static void SameSeries<T>(IReadOnlyList<T> expected, IReadOnlyList<T> actual, string where)
    {
        for (var i = 0; i < Math.Min(expected.Count, actual.Count); i++)
        {
            if (!EqualityComparer<T>.Default.Equals(expected[i], actual[i]))
            {
                Same(expected[i], actual[i], where, i == 0 ? "first item" : $"item {i + 1} after {expected[i - 1]}");
            }
        }

        Same(expected.Count, actual.Count, where, "item count");
    }

    private static void Same<T>(T expected, T actual, string where, string field) =>
        Assert.True(EqualityComparer<T>.Default.Equals(expected, actual),
            $"{where}: {field}, expected {expected}, C#/actual {actual}");

    private static void Near(double expected, double actual, string where, string field, double tolerance = (double)MoneyTolerance) =>
        Assert.True(Math.Abs(expected - actual) <= tolerance,
            $"{where}: {field}, expected {expected:R}, C#/actual {actual:R} (absolute tolerance {tolerance:R})");

    private static void Price(double expected, double actual, decimal tick, string where, string field)
    {
        const double representationTolerance = 0.000000000001;
        var expectedTicks = Math.Round(expected / (double)tick);
        if (Math.Abs((double)tick * expectedTicks - expected) <= representationTolerance)
        {
            var actualTicks = Math.Round(actual / (double)tick);
            Near((double)tick * actualTicks, actual, where, field + " grid alignment", representationTolerance);
            Same(expectedTicks, actualTicks, where, field + " ticks");
        }
        else
        {
            Near(expected, actual, where, field + " off tick", representationTolerance);
        }
    }

    private static string PreviousState(ReplayReport report, long time)
    {
        var previousIndex = (time - report.StartMs) / PreparedReplay.MinuteMs - 2;
        return previousIndex >= 0 && previousIndex < report.Replay.Minutes.Count
            ? $"previous completed minute {report.Replay.Minutes[(int)previousIndex]}"
            : "at opening boundary";
    }

    private static long Lots(double quantity, double step, string where, string source)
    {
        var lots = checked((long)Math.Round(quantity / step));
        Near(lots * step, quantity, where, source + " quantity grid alignment", Math.Abs(step) * 0.000000001);
        return lots;
    }
    private static DateTimeOffset Utc(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms);
    private static long Epoch(JsonElement value, string name) =>
        value.GetProperty(name).GetDateTimeOffset().ToUnixTimeMilliseconds();
    private static string Text(JsonElement value, string name) => value.GetProperty(name).GetString()!;
    private static double Number(JsonElement value, string name) => value.GetProperty(name).GetDouble();
    private static double? Optional(JsonElement value, string name) =>
        value.GetProperty(name).ValueKind == JsonValueKind.Null ? null : Number(value, name);
    private static decimal Decimal(string value) => decimal.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture);
}
