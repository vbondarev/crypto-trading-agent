using System.Globalization;
using System.Text;
using System.Text.Json;
using Analytics.Commands;
using Simulator.Application.Studies;
using Simulator.Core.Exits;
using Simulator.Core.History;
using Simulator.Core.Indicators;
using Simulator.Core.Replay;
using Simulator.Core.Signals;
using Simulator.Core.Tests.Fixtures;
using Simulator.Core.Tests.Indicators;
using Xunit;

namespace Simulator.Core.Tests.Replay;

internal sealed record ExitResearchFixture(string Label, ExitResearchData Data, FrozenEntrySignals Entries,
    ExitResearchPlan? Plan, ReplayOptions? FixedEngine, double[]? FixedTargets, int Horizon, double Strong)
{
    internal static ExitResearchFixture Read(string file)
    {
        using var doc = JsonDocument.Parse(File.ReadAllBytes(file));
        return Read(doc.RootElement);
    }

    internal static ExitResearchFixture Read(JsonElement input)
    {
        var rows = input.GetProperty("rows").EnumerateArray().Select(Bar).ToArray();
        var marks = input.GetProperty("marks").EnumerateArray().Select(Price).ToArray();
        var warm = input.GetProperty("warm").EnumerateObject().ToDictionary(pair => int.Parse(pair.Name, CultureInfo.InvariantCulture),
            pair => pair.Value.EnumerateArray().Select(Bar).ToArray());
        var item = input.GetProperty("instrument");
        var lot = item.GetProperty("lotSizeFilter");
        var tick = item.GetProperty("priceFilter").GetProperty("tickSize");
        var priceTick = tick.ValueKind == JsonValueKind.String
            ? decimal.Parse(tick.GetString()!, CultureInfo.InvariantCulture) : tick.GetDecimal();
        var instrument = new InstrumentRules(priceTick, Number(lot, "qtyStep"),
            Number(lot, "minOrderQty"), Number(lot, "minNotionalValue", 0));
        var data = new ExitResearchData(rows, marks, input.GetProperty("start").GetInt64(), input.GetProperty("end").GetInt64(),
            instrument, input.GetProperty("funding").Deserialize<Dictionary<long, double>>()!,
            (int)Number(item, "fundingInterval"), warm);
        var csv = Encoding.UTF8.GetBytes(input.GetProperty("signalsCsv").GetString()!);
        var label = input.GetProperty("label").GetString()!;
        var fixedPlan = input.GetProperty("fixed");
        if (fixedPlan.ValueKind != JsonValueKind.Null)
        {
            return new(label, data, data.ReadEntrySignals(csv, "entry", 1), null, Engine(fixedPlan.GetProperty("engine")),
                fixedPlan.GetProperty("targets").Deserialize<double[]>(), (int)Number(fixedPlan, "reference_horizon_minutes"),
                Number(fixedPlan, "strong_continuation_usdt"));
        }

        var plan = ReadMatrixPlan(input.GetProperty("plan"), (id, count) => data.ReadEntrySignals(csv, id, count));
        return new(label, data, plan.Pairs[0].Entries, plan, null, null, 0, 0);
    }

    internal static ExitResearchPlan ReadMatrixPlan(JsonElement plan, Func<string, int, FrozenEntrySignals> bindSignals)
    {
        var pairs = plan.GetProperty("pairs").EnumerateArray().Select(pair => new ExitResearchPair(
            Text(pair, "id")!, bindSignals(Text(pair, "entry_id")!, (int)Number(pair, "expected_signals")),
            Engine(pair.GetProperty("engine")))).ToArray();
        var takes = plan.GetProperty("take_profits").EnumerateArray().Select(take =>
        {
            var cfg = take.GetProperty("engine");
            var exit = Text(cfg, "exit");
            var filter = Text(take, "indicator");
            return new ExitResearchTake(Text(take, "id")!, filter is null ? exit! : "signal", NullableNumber(cfg, "pnl"),
                exit == "partial" ? Partial(cfg) : null, filter);
        }).ToArray();
        var protections = plan.GetProperty("protections").EnumerateArray().Select(stop => new ExitResearchProtection(Text(stop, "id")!,
            Text(stop, "indicator"), NullableNumber(stop, "offset"))).ToArray();
        var filters = plan.GetProperty("filters").EnumerateObject().ToDictionary(filter => filter.Name,
            filter => filter.Value.EnumerateArray().Select(group => group.EnumerateArray().Select(Condition).ToArray()).ToArray());
        var rules = plan.GetProperty("rules");
        var guards = new ExitResearchRules(checked((int)(Number(rules, "reference_horizon_days") * 1440)),
            Number(rules, "strong_reference_peak_usdt"), Number(rules, "loss_limit_usdt"), Number(rules, "drawdown_limit_usdt"),
            Number(rules, "mean_giveback_limit_usdt"), Number(rules, "strong_median_missed_limit_usdt"),
            (int)Number(rules, "minimum_strong_observations"));
        return new(plan.GetProperty("validation_start_ms").GetInt64(), pairs, takes, protections, filters, guards);
    }

    internal ExitMatrixResult? Verify(JsonElement expected, ExitMatrixResult? computed = null)
    {
        Assert.Equal(expected.GetProperty("signalSha256").GetString(), Entries.Sha256);
        if (Plan is { } plan)
        {
            var result = computed ?? ExitResearch.RunMatrix(Data, plan);
            ExitResearchComparison.VerifyMatrix(Label, expected, result);
            return result;
        }

        var fixedResult = ExitResearch.CompareFixed(Data, Entries, FixedEngine!, FixedTargets![0], FixedTargets[1], Horizon, Strong);
        ExitResearchComparison.VerifyFixed(Label, expected, fixedResult);
        return null;
    }

    private static Candle Price(JsonElement bar) =>
        new(bar[0].GetInt64(), bar[1].GetDouble(), bar[2].GetDouble(), bar[3].GetDouble(), bar[4].GetDouble());
    private static HistoryBar Bar(JsonElement bar) => new(Price(bar), bar[5].GetDouble(), bar[6].GetDouble());

    private static ReplayOptions Engine(JsonElement cfg) =>
        new(Number(cfg, "deposit_usdt"), Number(cfg, "leverage"), Number(cfg, "maker_fee"), Number(cfg, "taker_fee"),
            Number(cfg, "pnl", 0), Calculation: "Candle", Side: Number(cfg, "side") > 0 ? "LONG" : "SHORT",
            NextOpen: Flag(cfg, "next_open"), FirstOrderOffset: Number(cfg, "first_order_offset", 0),
            Stop: NullableNumber(cfg, "stop"), Reinvest: Number(cfg, "reinvest"), Slippage: Number(cfg, "slippage"))
        {
            Grid = new(cfg.GetProperty("offsets").Deserialize<double[]>()!, cfg.GetProperty("weights").Deserialize<double[]>()!,
                Text(cfg, "mode")!, Flag(cfg, "one_fill"), (int?)NullableNumber(cfg, "max_resting_limits"), NullableNumber(cfg, "pull_up"),
                Text(cfg, "limit_entry_priority") ?? "pull_up", Text(cfg, "limit_rounding"), Flag(cfg, "allow_entry_on_exit_bar")),
            StopBasis = Text(cfg, "stop_basis") ?? "anchor_additive",
            StopClose = Flag(cfg, "stop_close"),
        };

    private static PartialExitOptions Partial(JsonElement config) => new(config.GetProperty("take_profits").EnumerateArray()
        .Select(level => new TakeProfitLevel(Number(level, "offset"), Number(level, "share"))).ToArray(),
        config.TryGetProperty("break_even", out var protection) && protection.ValueKind != JsonValueKind.Null
            ? new(Text(protection, "basis")!, Number(protection, "offset")) : null);

    private static SignalCondition Condition(JsonElement spec) => new(Operand(spec.GetProperty("left")), Text(spec, "operator") switch
    {
        "lt" => SignalOperator.LessThan,
        "gt" => SignalOperator.GreaterThan,
        "cross_up" => SignalOperator.CrossUp,
        "cross_down" => SignalOperator.CrossDown,
        var op => throw new InvalidDataException(op),
    }, Operand(spec.GetProperty("right")));

    private static SignalOperand Operand(JsonElement spec)
    {
        var name = Text(spec, "name");
        var kind = name switch
        {
            "Constant" => ClosedValueKind.Constant,
            "Candle" => ClosedValueKind.Candle,
            "Exponential Moving Average" => ClosedValueKind.ExponentialMovingAverage,
            "Relative Strength Index" => ClosedValueKind.RelativeStrengthIndex,
            "Money Flow Index" => ClosedValueKind.MoneyFlowIndex,
            "MACD (Trend)" => ClosedValueKind.MacdTrend,
            "Parabolic SAR" => ClosedValueKind.ParabolicSar,
            _ => ClosedValueKind.Research,
        };
        var closed = kind == ClosedValueKind.Research ? ResearchFixture.ReadSpec(spec) :
            new ClosedIndicatorSpec(kind, (int)Number(spec, "tf", 0))
            {
                Constant = Number(spec, "value", 0),
                Field = Enum.Parse<CandleField>(Text(spec, "source") ?? "close", ignoreCase: true),
                Period = (int)Number(spec, "period", 0),
                Fast = (int)Number(spec, "fast", 0),
                Slow = (int)Number(spec, "slow", 0),
                Start = Number(spec, "start", 0),
                Increment = Number(spec, "increment", 0),
                Maximum = Number(spec, "maximum", 0),
            };
        return new(closed, (int)Number(spec, "shift", 0));
    }

    private static string? Text(JsonElement v, string name) => v.TryGetProperty(name, out var item) ? item.GetString() : null;
    private static bool Flag(JsonElement v, string name) => v.TryGetProperty(name, out var item) && item.GetBoolean();
    private static double Number(JsonElement v, string name, double? fallback = null) =>
        NullableNumber(v, name) ?? fallback ?? throw new InvalidDataException($"Missing numeric parameter {name}.");
    private static double? NullableNumber(JsonElement v, string name) =>
        !v.TryGetProperty(name, out var item) || item.ValueKind == JsonValueKind.Null ? null :
            item.ValueKind == JsonValueKind.String ? double.Parse(item.GetString()!, CultureInfo.InvariantCulture) : item.GetDouble();
}
