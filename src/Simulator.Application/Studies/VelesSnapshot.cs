using Simulator.Core.Indicators;
using Simulator.Core.Replay;
using Simulator.Core.Signals;

namespace Simulator.Application.Studies;

internal sealed record VelesSnapshot(string ResearchId, string Market, DateTimeOffset? Retrieved,
    string Version, VelesRule[] Rules, string[] Signals, VelesLimit[] Modes, string Fingerprint)
{
    internal const string Source = "Veles MCP · list_bot_conditions";
    internal const string Documents = "docs/platforms/veles.md · 2026-10-15 · §1.1 V-01 · Полный список настроек бота";
    internal const string Mapping = "OPERATION/CLOSE/1"; // Формат архивов #261.
    internal const string LocalVersion = "local-1";

    internal static VelesSnapshot Local(string id, string market)
    {
        VelesRule[] rules =
        [
            new("CANDLE", 0, 0, ["OPEN", "HIGH", "LOW", "CLOSE", "VOLUME"]),
            new("RSI", 2, 100, ["CLOSE"]), new("EMA", 2, 100, ["CLOSE"]), new("MFI", 2, 100, ["CLOSE"]),
        ];
        var limits = new List<VelesLimit>
        {
            new("SIMPLE", "count", true, 1, 1),
            new("profit.SINGLE", "percent", Above: 0, Below: 100),
            new("stopLoss.indent", "percent", Above: 0, Below: 100),
            new("profit.SIGNAL", "percent", Above: 0, Below: 100),
        };
        foreach (var mode in new[] { "CUSTOM", "SIGNAL", "profit.MULTIPLE" })
        {
            limits.Add(new(mode, "count", true, 1));
            limits.Add(new(mode + ".indent", "percent", Minimum: 0, Below: 100));
            limits.Add(new(mode + ".volume", "percent", Above: 0, Maximum: 100));
        }
        var fingerprint = StrategySearch.Digest(new { LocalVersion, rules, limits });
        return new(id, market, null, LocalVersion, rules, [], [.. limits], fingerprint);
    }

    internal static VelesSnapshot Create(string id, string market, VelesRule[] rules, string[] signals, VelesLimit[] modes)
    {
        var value = new VelesSnapshot(id, market, DateTimeOffset.UtcNow, Mapping, rules, signals, modes, "");
        return value with { Fingerprint = StrategySearch.Digest(value) };
    }

    internal bool ValidArchive(string id, string market) => ResearchId == id && Market == market && Version == Mapping && Retrieved != null &&
        Rules is { Length: > 0 } && Signals != null && Modes is { Length: > 0 } && Fingerprint == StrategySearch.Digest(this with { Fingerprint = "" });

    internal string Validate(StrategyTrial trial)
    {
        var signals = trial.Signals;
        var options = trial.Options;
        if (options.Grid is { } ordersToCheck && (ordersToCheck.Offsets == null || ordersToCheck.Weights == null) ||
            options.PartialExit is { Takes: null } ||
            signals.Add != null && options.Grid?.Mode != "SIGNAL" ||
            (signals.Stop == null) != (options.SignalStop == null) ||
            options.Exit == "partial" && signals.Exit != null)
        {
            throw new InvalidDataException("Стадии Add, Stop или Exit несовместимы с выбранным режимом.");
        }
        // ReplayGrid делит веса на сумму. Разрешены только исходные доли полного депозита.
        // У SIMPLE произвольный ряд не подтверждает распределение по параметрам Veles.
        if (options.Grid is { } gridInput)
        {
            if (gridInput.Mode is not ("SIMPLE" or "CUSTOM" or "SIGNAL"))
            {
                throw new InvalidDataException("Неизвестный режим сетки. Допустимы SIMPLE, CUSTOM и SIGNAL.");
            }
            if (gridInput.Mode == "SIMPLE" || gridInput.Weights.Any(w => !double.IsFinite(w) || w <= 0 || w > 1) ||
                gridInput.Weights.Sum(VelesLimit.Exact) != 1m)
            {
                throw new InvalidDataException("Требуются доли на 100% и подтверждённая схема сетки.");
            }
        }
        PreparedReplay.ValidateOptions(options);
        var mode = options.Grid?.Mode ?? "SIMPLE";
        var profit = options.Exit switch
        {
            "fixed" => "profit.SINGLE", "signal" => "profit.SIGNAL", "partial" => "profit.MULTIPLE",
            _ => throw new InvalidDataException("Неподдерживаемый тип выхода или индикатора."),
        };
        var applied = new SortedDictionary<string, VelesLimit>(StringComparer.Ordinal);
        void Check(string field, double value)
        {
            var limit = Modes.SingleOrDefault(r => r.Field == field) ?? throw new InvalidDataException("Отсутствует правило параметра.");
            limit.Check(value);
            applied[field] = limit;
        }
        Check(mode, options.Grid?.Offsets.Length ?? 1);
        if (options.Grid is { } orders && mode != "SIMPLE")
        {
            foreach (var offset in orders.Offsets)
            {
                Check(mode + ".indent", offset);
            }
            foreach (var weight in orders.Weights)
            {
                Check(mode + ".volume", weight);
            }
        }
        if (options.PartialExit != null)
        {
            if (options.PartialExit.Takes.Sum(t => VelesLimit.Exact(t.Share)) != 1m)
            {
                throw new InvalidDataException("Сумма долей выходов должна составлять 100%.");
            }
            Check(profit, options.PartialExit.Takes.Length);
            foreach (var take in options.PartialExit.Takes)
            {
                Check(profit + ".indent", take.Offset);
                Check(profit + ".volume", take.Share);
            }
        }
        else
        {
            Check(profit, options.Exit == "signal" ? options.SignalTakeThreshold ?? throw new InvalidDataException("Не указан порог сигнального выхода.") : options.TakeProfit);
        }
        if (options.Stop is { } stop)
        {
            Check("stopLoss.indent", stop);
        }
        if (signals.Mode != SignalScheduleMode.UnionCloses || signals.LegacyAddUsesExitSignals ||
            signals.LegacyTriggerMinutes != null || !options.NextOpen || options.Exit == "fixed" && (options.TakeProfit is <= 0 or >= 1) ||
            options.Stop is <= 0 or >= 1 || options.FirstOrderOffset is < 0 or >= 1 ||
            options.Exit is not ("fixed" or "signal" or "partial") ||
            options.Exit == "signal" && signals.Exit == null || options.SignalStop != null && signals.Stop == null ||
            options.Grid?.Mode == "SIGNAL" && signals.Add == null ||
            options.Grid is { } grid && (grid.Mode is not ("SIMPLE" or "CUSTOM" or "SIGNAL") ||
                grid.Offsets is not { Length: > 0 } || grid.Weights?.Length != grid.Offsets.Length ||
                grid.Offsets.Any(x => x is < 0 or >= 1) || grid.Weights.Any(x => x <= 0)))
        {
            throw new InvalidDataException("Нет подтверждения режима или единиц локальной модели.");
        }

        var used = new SortedDictionary<string, VelesRule>(StringComparer.Ordinal);
        void Operand(SignalOperand operand)
        {
            var spec = operand.Spec;
            if (spec.Kind == ClosedValueKind.Constant && operand.Shift == 0 &&
                spec == new ClosedIndicatorSpec(ClosedValueKind.Constant) { Constant = spec.Constant } &&
                double.IsFinite(spec.Constant))
            {
                return;
            }
            var key = spec.Kind switch
            {
                ClosedValueKind.Candle => "CANDLE",
                ClosedValueKind.RelativeStrengthIndex => "RSI",
                ClosedValueKind.ExponentialMovingAverage => "EMA",
                ClosedValueKind.MoneyFlowIndex => "MFI",
                _ => throw new InvalidDataException("Неподдерживаемый тип выхода или индикатора."),
            };
            var rule = Rules.SingleOrDefault(r => r.Key == key) ?? throw new InvalidDataException("Отсутствует правило параметра.");
            var expected = new ClosedIndicatorSpec(spec.Kind, spec.IntervalMinutes);
            if (key == "CANDLE")
            {
                expected = expected with { Field = spec.Field };
            }
            else
            {
                expected = expected with { Period = spec.Period };
            }
            if (operand.Shift is < 0 or > 100 || spec.IntervalMinutes is < 1 or > 129600 || spec != expected ||
                spec.Period < rule.Minimum || spec.Period > rule.Maximum ||
                !rule.Fields.Contains(spec.Field.ToString().ToUpperInvariant()))
            {
                throw new InvalidDataException("Недопустимый период, интервал, сдвиг или поле индикатора.");
            }
            used[key] = rule;
        }
        foreach (var stage in new[] { signals.Entry, signals.Exit, signals.Add, signals.Stop }.OfType<SignalStageRules>())
        {
            if (stage.Groups is not { Length: >= 1 and <= 10 } || stage.Clocks != null)
            {
                throw new InvalidDataException("Нужно от 1 до 10 групп без дополнительных часов.");
            }
            foreach (var group in stage.Groups)
            {
                if (group is not { Length: >= 1 and <= 50 })
                {
                    throw new InvalidDataException("В группе требуется от 1 до 50 условий.");
                }
                foreach (var condition in group)
                {
                    if (condition?.Left?.Spec == null || condition.Right?.Spec == null ||
                        !Enum.IsDefined(condition.Operator) || condition.Left.Spec.Kind == ClosedValueKind.Constant)
                    {
                        throw new InvalidDataException("Неизвестный оператор или недопустимые операнды условия.");
                    }
                    Operand(condition.Left);
                    Operand(condition.Right);
                }
            }
        }
        return StrategySearch.Digest(new { Version, applied, used });
    }
}
