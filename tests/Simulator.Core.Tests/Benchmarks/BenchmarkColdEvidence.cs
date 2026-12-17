using System.Text.Json;

namespace Simulator.Core.Tests.Benchmarks;

internal static class BenchmarkColdEvidence
{
    public static void Verify(BenchmarkScenario scenario, JsonElement cold)
    {
        switch (scenario.Method.Split('.')[^2])
        {
            case nameof(HistoryTimingTests):
                RequireCount(cold, "count", 3942);
                break;
            case nameof(MoneyTimingTests):
                RequireCount(cold.GetProperty("result"), "count", 3942);
                var full = BenchmarkInput.ReadJson(Path.Combine(scenario.Input.Directory, "full.json"));
                if (full.GetProperty("trade").GetArrayLength() != 3942)
                {
                    throw new InvalidDataException("Эталон денежных расчётов должен содержать 3942 минуты.");
                }
                break;
            case nameof(GridTimingTests):
                RequireCount(cold.GetProperty("result"), "count", 3942);
                VerifyGrid(scenario);
                break;
            case nameof(ClosedSeriesTimingTests):
                var series = cold.GetProperty("result");
                RequireCount(series, "candles", 5058);
                RequireCount(series, "indicatorSeries", 44);
                RequireCount(series, "points", 55638);
                RequireCount(series, "samples", 360);
                break;
            case nameof(SignalScheduleTimingTests):
                var result = cold.GetProperty("result");
                int[] expected = scenario.Name == "union" ? [908, 1147, 2233, 862] : [525, 581, 1042, 282];
                string[] stages = ["Entry", "Exit", "Add", "Stop"];
                foreach (var (stage, count) in stages.Zip(expected))
                {
                    RequireCount(result.GetProperty(stage), "events", count);
                }
                break;
            case nameof(ReplayReuseTimingTests) when scenario.Name == "disk":
                var history = cold.GetProperty("result");
                RequireCount(history, "count", 3942);
                RequireCount(history, "funding", 9);
                break;
        }
    }

    private static void VerifyGrid(BenchmarkScenario scenario)
    {
        if (scenario.VerifyOpenRemainder)
        {
            var reference = BenchmarkInput.ReadJson(Path.Combine(scenario.Input.Directory, scenario.Name + "-expected.json"));
            var position = reference.GetProperty("series").GetProperty("position");
            if (position.GetProperty("exitLegs").GetArrayLength() == 0 || position.GetProperty("breakEvenPrice").ValueKind != JsonValueKind.Number)
            {
                throw new InvalidDataException("Эталон не подтверждает защищённый остаток после частичного выхода.");
            }
        }

        if (scenario.Input.Location == "SIMULATOR_TICK_ARCHIVE")
        {
            var reference = BenchmarkInput.ReadJson(Path.Combine(scenario.Input.Directory, scenario.Name + "-expected.json"));
            var decisions = reference.GetProperty("events").EnumerateArray()
                .Where(item => item.GetProperty("kind").GetString() == "trade_tick_order")
                .Select(item => item.GetProperty("decision").GetString()).ToArray();
            var decision = scenario.Name == "take-first" ? "take_first" : "stop_priority";
            if (decisions.Length != 1 || decisions[0] != decision)
            {
                throw new InvalidDataException($"Тиковый эталон должен подтверждать решение {decision}.");
            }
        }
    }

    private static void RequireCount(JsonElement value, string field, int expected)
    {
        if (value.GetProperty(field).GetInt32() != expected)
        {
            throw new InvalidDataException($"Поле {field} должно содержать {expected}.");
        }
    }
}
