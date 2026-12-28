using System.Text.Json;
using Simulator.Application.Studies;
using Simulator.Contracts.Studies;
using Xunit;
using static Simulator.Application.Studies.HypothesisCatalog;

namespace Simulator.Core.Tests.Application;

public sealed partial class HypothesisTests
{
    internal static StructureOptions Profile() => new()
    {
        Window = 5, Period = 14, Multiplier = 1, Scales = ["H1"], Horizons = [4],
        Depths = [1], Continuations = [1], BounceDistances = [1], PercentZones = [1], AtrZones = [1],
        Costs = [new(1, 1), new(2, 1), new(1, 2)], Reversals = [0.5m, 1, 2, 3, 5],
    };

    [Fact]
    public void EmptySlicesStillSpendTheFamilyBudget()
    {
        var settings = Profile();
        var rows = Enumerate("BTCUSDT", settings).ToArray();
        Assert.Equal(rows.Length, rows.Distinct().Count());
        // 14 окон и фильтров + 12 индикаторов + 5 разворотов + 4 RSI.
        // Для depth ещё шкала, RSI×момент и объединённый контраст глубины.
        // Для exit шкала, объём до и 2 взаимодействия плюс 2 объединённых.
        // Для bounce две зоны, три подтверждения и три фильтра.
        Assert.Equal(2 * (4 * (38 + 39 + 43) + 2), rows.Length);
        Assert.Equal(6, rows.Where(t => t.Family == Interaction).Select(t => t.Variant).Distinct().Count());
        Assert.DoesNotContain(rows, t => t.Slice.Market.Contains("BTCUSDT"));
        var date = DateTimeOffset.UnixEpoch;
        var form = new Conditions("BTCUSDT", "LONG", date, date.AddDays(40), 50, 500, 5, 50, 10, 10, 20);
        var run = new Research("test", form, "v", 0) { DataVersion = "1" };
        var pinned = ComparisonPolicy.Pin(run, settings, date);
        using var request = JsonDocument.Parse(pinned.Comparison!.Request);
        Assert.Equal(rows.Length + 24, request.RootElement.GetProperty("statistics").GetProperty("m").GetInt32());
        var late = ComparisonPolicy.Pin(run with { Issued = new(1, date, 1, "history", "a", "1") }, settings, date);
        Assert.True(late.Comparison!.Exposed);
        settings.Inference.AgeBars++;
        Assert.NotEqual(settings.Fingerprint, pinned.Comparison.Configuration);
    }
}
