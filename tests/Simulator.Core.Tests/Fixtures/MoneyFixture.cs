using System.Text.Json;
using Simulator.Core.History;
using Simulator.Core.Replay;

namespace Simulator.Core.Tests.Fixtures;

internal sealed record MoneyFixture(Candle[] Trade, Candle[] Mark, long Start, long End,
    long[] Signals, InstrumentRules Instrument, ReplayOptions Options, Dictionary<long, double> Funding)
{
    internal ReplayActionStreams? Actions { get; init; }
    internal TickMinuteInput[]? TickMinutes { get; init; }
    internal string? MarketSymbol { get; init; }

    internal sealed record TickMinuteInput(long StartMs, double Volume, TradeTick[] Ticks);
    internal static MoneyFixture Read(JsonElement root, JsonElement? shared = null) =>
        new(S01Fixture.ReadBars((shared ?? root).GetProperty("trade")), S01Fixture.ReadBars((shared ?? root).GetProperty("mark")),
            root.GetProperty("startMs").GetInt64(), root.GetProperty("endMs").GetInt64(),
            root.GetProperty("signals").Deserialize<long[]>(S01Fixture.Json)!,
            (shared ?? root).GetProperty("instrument").Deserialize<InstrumentRules>(S01Fixture.Json)!,
            root.GetProperty("options").Deserialize<ReplayOptions>(S01Fixture.Json)!,
            (shared ?? root).GetProperty("funding").Deserialize<Dictionary<long, double>>(S01Fixture.Json)!)
        {
            Actions = root.TryGetProperty("actions", out var actions)
                ? actions.Deserialize<ReplayActionStreams>(S01Fixture.Json) : null,
            TickMinutes = root.TryGetProperty("tradeTickMinutes", out var minutes)
                ? minutes.Deserialize<TickMinuteInput[]>(S01Fixture.Json) : null,
            MarketSymbol = root.TryGetProperty("marketSymbol", out var symbol) ? symbol.GetString() : null,
        };

    internal static MoneyFixture Read(string path)
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(path));
        return Read(document.RootElement);
    }

    internal PreparedReplay Prepare(string? side = null)
    {
        var options = side is null ? Options : Options with { Side = side };
        if (TickMinutes is null)
        {
            return new(Trade, Mark, Start, End, Signals, Instrument, options, Funding, Actions);
        }

        var volumes = TickMinutes.ToDictionary(minute => minute.StartMs, minute => minute.Volume);
        var candles = Trade.Select(bar => new HistoryBar(bar, volumes.GetValueOrDefault(bar.StartMs))).ToArray();
        return PrepareWithTicks(candles, Mark, Funding, options);
    }

    internal PreparedReplay PrepareWithTicks(IReadOnlyList<HistoryBar> trade, IReadOnlyList<Candle> mark,
        IReadOnlyDictionary<long, double> funding, ReplayOptions options) =>
        new(trade, mark, Start, End, Signals, Instrument, options, funding, Actions,
            MarketSymbol ?? throw new InvalidDataException("Market symbol is required with Trade ticks."),
            TickMinutes!.Select(minute => new TradeTickBatch(minute.StartMs, minute.Ticks)).ToArray());

    internal static SeriesResult Expected(string path) =>
        JsonSerializer.Deserialize<SeriesResult>(File.ReadAllBytes(path), S01Fixture.Json)!;
}
