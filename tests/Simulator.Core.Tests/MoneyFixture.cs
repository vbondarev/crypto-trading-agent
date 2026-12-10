using System.Text.Json;
using Simulator.Core;

namespace Simulator.Core.Tests;

internal sealed record MoneyFixture(Candle[] Trade, Candle[] Mark, long Start, long End,
    long[] Signals, InstrumentRules Instrument, ReplayOptions Options, Dictionary<long, double> Funding)
{
    internal static MoneyFixture Read(JsonElement root) =>
        new(S01Fixture.ReadBars(root.GetProperty("trade")), S01Fixture.ReadBars(root.GetProperty("mark")),
            root.GetProperty("startMs").GetInt64(), root.GetProperty("endMs").GetInt64(),
            root.GetProperty("signals").Deserialize<long[]>(S01Fixture.Json)!,
            root.GetProperty("instrument").Deserialize<InstrumentRules>(S01Fixture.Json)!,
            root.GetProperty("options").Deserialize<ReplayOptions>(S01Fixture.Json)!,
            root.GetProperty("funding").Deserialize<Dictionary<long, double>>(S01Fixture.Json)!);

    internal static MoneyFixture Read(string path)
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(path));
        return Read(document.RootElement);
    }

    internal PreparedReplay Prepare(string? side = null) =>
        new(Trade, Mark, Start, End, Signals, Instrument, side is null ? Options : Options with { Side = side }, Funding);

    internal static SeriesResult Expected(string path) =>
        JsonSerializer.Deserialize<SeriesResult>(File.ReadAllBytes(path), S01Fixture.Json)!;
}
