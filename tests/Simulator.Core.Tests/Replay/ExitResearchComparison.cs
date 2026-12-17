using System.Globalization;
using System.Text.Json;
using Simulator.Core.Exits;
using Simulator.Core.Tests.Veles;
using Xunit;

namespace Simulator.Core.Tests.Replay;

internal static class ExitResearchComparison
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    internal static void VerifyMatrix(string label, JsonElement expected, ExitMatrixResult result)
    {
        Assert.Equal(expected.GetProperty("combinations").GetInt32(), result.CombinationsPerPair);
        Assert.Equal(expected.GetProperty("funding").GetInt32(), result.FundingRecords);
        var windows = expected.GetProperty("windows");
        foreach (var (window, start, end) in new[]
        {
            ("train", result.StartMs, result.ValidationStartMs),
            ("validation", result.ValidationStartMs, result.EndMs),
            ("year", result.StartMs, result.EndMs),
        })
        {
            var interval = windows.GetProperty(window);
            Assert.Equal(start, interval[0].GetDateTimeOffset().ToUnixTimeMilliseconds());
            Assert.Equal(end, interval[1].GetDateTimeOffset().ToUnixTimeMilliseconds());
        }
        var pairs = expected.GetProperty("pairs");
        Assert.Equal(pairs.GetArrayLength(), result.Pairs.Count);
        for (var index = 0; index < result.Pairs.Count; index++)
        {
            var a = result.Pairs[index];
            var e = pairs[index];
            Assert.Equal(e.GetProperty("id").GetString(), a.Id);
            Assert.Equal(e.GetProperty("entry_id").GetString(), a.EntryId);
            Assert.Equal(e.GetProperty("selected_on_training").GetString(), a.SelectedOnTraining);
            Assert.Equal(e.GetProperty("validation_status").GetString(), a.Validation.Status);
            Assert.Equal(e.GetProperty("selection_validated").GetBoolean(), a.Validation.Passed);
            Assert.Equal(e.GetProperty("validation_reasons").Deserialize<string[]>(), a.Validation.Reasons);
            foreach (var window in e.GetProperty("windows").EnumerateObject())
            {
                var summaries = a.Windows[window.Name];
                Assert.Equal(window.Value.GetArrayLength(), summaries.Count);
                for (var i = 0; i < summaries.Count; i++)
                {
                    MatchFields(window.Value[i], summaries[i], $"{label}/{a.Id}/{window.Name}/{summaries[i].Case}", ["engine"]);
                }
            }
        }

        var rows = expected.GetProperty("matrix");
        Assert.Equal(rows.GetArrayLength(), result.Matrix.Count);
        for (var i = 0; i < result.Matrix.Count; i++)
        {
            var a = result.Matrix[i];
            var e = rows[i];
            var row = $"{label}/matrix/{i}";
            Check(e, "pair", a.Pair, row);
            Check(e, "window", a.Window, row);
            Check(e, "case", a.Case, row);
            if (a.Summary is not null)
            {
                Check(e, "take", a.Take, row);
                Check(e, "protection", a.Protection, row);
            }
            else
            {
                using var take = JsonDocument.Parse(e.GetProperty("take").GetString()!.Replace('\'', '"'));
                using var protection = JsonDocument.Parse(e.GetProperty("protection").GetString()!.Replace('\'', '"'));
                Assert.Equal(take.RootElement.GetProperty("id").GetString(), a.TakeWithoutValidation?.Id);
                Assert.Equal(take.RootElement.GetProperty("engine").GetProperty("pnl").GetDouble(), a.TakeWithoutValidation?.Profit);
                Assert.Equal(protection.RootElement.GetProperty("id").GetString(), a.ProtectionWithoutValidation?.Id);
            }
            Check(e, "raw_signals", a.RawSignals, row);
            Check(e, "validation_status", a.Validation?.Status ?? "", row);
            if (a.Validation is { } validation)
            {
                Assert.Equal(JsonSerializer.Deserialize<string[]>(e.GetProperty("validation_reasons").GetString()!), validation.Reasons);
            }
        }

        var trades = expected.GetProperty("trades");
        Assert.Equal(trades.GetArrayLength(), result.Trades.Count);
        for (var i = 0; i < result.Trades.Count; i++)
        {
            var e = trades[i];
            var a = result.Trades[i];
            var key = $"{label}/trades/{i}";
            Check(e, "pair", a.Pair, key);
            Check(e, "window", a.Window, key);
            Check(e, "case", a.Case, key);
            CheckTrade(e, a.Trade, key, matrix: true);
        }
    }

    internal static void VerifyFixed(string label, JsonElement expected, FixedExitComparison actual)
    {
        foreach (var (index, study) in new[] { (0, actual.Near), (1, actual.Far) })
        {
            var e = expected.GetProperty("results")[index];
            var key = $"{label}/{study.Name}";
            MatchFields(e, new
            {
                study.Name,
                study.NetUsdtPerOriginalSignal,
                TotalNet = study.NetUsdt,
                EquityDd = study.DrawdownUsdt,
                study.MedianHours,
                study.Retention,
                study.RetentionStrong,
                study.OutsideReference,
                study.CutoffCensored,
            }, key, onlyActual: true);
            var trades = expected.GetProperty("trades").GetProperty(study.Name);
            Assert.Equal(trades.GetArrayLength(), study.Trades.Count);
            for (var i = 0; i < study.Trades.Count; i++)
            {
                CheckTrade(trades[i], study.Trades[i], $"{key}/trade/{i}", matrix: false);
            }

            var curve = expected.GetProperty("equity").GetProperty(study.Name);
            Assert.Equal(curve.GetArrayLength(), study.EquityCurve.Count);
            for (var i = 0; i < study.EquityCurve.Count; i++)
            {
                var point = study.EquityCurve[i];
                Check(curve[i], "utc", Iso(point.TimeMs), key);
                Check(curve[i], "realized", point.Realized, key);
                Check(curve[i], "open_net", point.OpenNet, key);
                Check(curve[i], "total_net", point.TotalNet, key);
                Check(curve[i], "budget", point.Budget, key);
            }
        }
        VelesFixture.Match(expected.GetProperty("pairedRetention"), JsonSerializer.SerializeToElement(actual.PairedRetention, Json), label);
    }

    private static void MatchFields(JsonElement expected, object actual, string label, string[]? ignore = null, bool onlyActual = false)
    {
        var projected = JsonSerializer.SerializeToElement(actual, Json);
        if (onlyActual)
        {
            foreach (var field in projected.EnumerateObject())
            {
                VelesFixture.Match(expected.GetProperty(field.Name), field.Value, $"{label}.{field.Name}");
            }

            return;
        }
        foreach (var field in expected.EnumerateObject())
        {
            if (ignore is null || !ignore.Contains(field.Name))
            {
                VelesFixture.Match(field.Value, projected.GetProperty(field.Name), $"{label}.{field.Name}");
            }
        }
    }

    private static void CheckTrade(JsonElement expected, ResearchedTrade actual, string key, bool matrix)
    {
        var trade = actual.Execution;
        var continuation = actual.Continuation;
        Check(expected, "entry_utc", Iso(trade.EntryMs), key);
        Check(expected, "exit_utc", Iso(trade.ExitMs), key);
        Check(expected, "duration_hours", (trade.ExitMs - trade.EntryMs) / 3_600_000.0, key);
        Check(expected, "filled", trade.FilledOrders, key);
        Check(expected, "average_entry", trade.EntryPrice, key);
        Check(expected, "exit_price", trade.ExitPrice, key);
        Check(expected, "quantity", trade.Quantity, key);
        Check(expected, "notional", actual.Statistics.Notional, key);
        Check(expected, "price_pnl", trade.PricePnl, key);
        Check(expected, "fees", actual.Statistics.Fees, key);
        Check(expected, "funding", trade.Funding, key);
        Check(expected, "net", trade.Net, key);
        Check(expected, "mpu", -actual.Statistics.TradeMpu, key);
        Check(expected, "exit_reason", trade.Reason, key);
        Check(expected, "signal_ms", actual.SignalMs, key);
        Check(expected, "exit_ms", trade.ExitMs, key);
        Check(expected, "peak_net_usdt", actual.PeakNetUsdt, key);
        Check(expected, "peak_giveback_usdt", actual.PeakGivebackUsdt, key);
        Check(expected, "reference_status", continuation.ReferenceStatus, key);
        Check(expected, "reference_peak_usdt", continuation.ReferencePeakUsdt, key);
        Check(expected, "reference_pnl_at_exit_usdt", continuation.ReferencePnlAtExitUsdt, key);
        Check(expected, "missed_continuation_observed_usdt", continuation.MissedContinuationObservedUsdt, key);
        Check(expected, "missed_continuation_usdt", continuation.MissedContinuationUsdt, key);
        Check(expected, "strong_continuation", continuation.StrongContinuation, key);
        if (matrix)
        {
            using var legs = JsonDocument.Parse(expected.GetProperty("exit_fills").GetString()!);
            var actualLegs = trade.ExitLegs.Select(leg => new
            {
                Utc = Iso(leg.TimeMs), leg.Reason, leg.Price, leg.Quantity, Notional = leg.Cost, leg.PricePnl,
                Fees = leg.EntryFee + leg.ExitFee, leg.Funding, leg.Net,
            }).ToArray();
            VelesFixture.Match(legs.RootElement, JsonSerializer.SerializeToElement(actualLegs, Json), key + ".exit_fills");
        }
    }

    private static string Iso(long time) => DateTimeOffset.FromUnixTimeMilliseconds(time)
        .ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture);

    private static void Check(JsonElement expected, string name, object? actual, string key)
    {
        var value = expected.GetProperty(name).GetString()!;
        var equal = actual switch
        {
            null => value == "",
            double number => double.TryParse(value, CultureInfo.InvariantCulture, out var reference)
                && Math.Abs(number - reference) <= Math.Max(1e-9, Math.Abs(reference) * 1e-10),
            _ => value == Convert.ToString(actual, CultureInfo.InvariantCulture),
        };
        Assert.True(equal, $"{key}.{name}: expected {value}, got {actual}");
    }
}
