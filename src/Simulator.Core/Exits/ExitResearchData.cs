using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.VisualBasic.FileIO;
using Simulator.Core.History;
using Simulator.Core.Indicators;
using Simulator.Core.Replay;

namespace Simulator.Core.Exits;

public sealed record FrozenEntrySignals(string EntryId, string Sha256, IReadOnlyList<long> Times);

public sealed class ExitResearchData
{
    private readonly Candle[] trade;
    private readonly Candle[] mark;
    private readonly Dictionary<long, double> funding;
    private readonly long origin;

    public ExitResearchData(IReadOnlyList<HistoryBar> trade, IReadOnlyList<Candle> mark, long startMs, long endMs,
        InstrumentRules instrument, IReadOnlyDictionary<long, double> funding, int fundingIntervalMinutes,
        IReadOnlyDictionary<int, HistoryBar[]>? warm = null)
    {
        if (trade.Count == 0 || trade.Count != mark.Count)
        {
            throw new ArgumentException("Expected simultaneous Trade and Mark histories.");
        }

        const long minute = PreparedReplay.MinuteMs;
        origin = trade[0].Prices.StartMs;
        var availableEnd = trade[^1].Prices.StartMs + minute;
        if (startMs < origin || endMs > availableEnd || startMs >= endMs || startMs % minute != 0 || endMs % minute != 0)
        {
            throw new ArgumentException("Expected a complete, aligned research window.");
        }

        for (var i = 0; i < trade.Count; i++)
        {
            var expected = origin + i * minute;
            PreparedReplay.ValidateCandle(trade[i].Prices, expected, nameof(trade));
            PreparedReplay.ValidateCandle(mark[i], expected, nameof(mark));
        }
        var coverage = HistoricalData.MeasureFundingCoverage(funding.Keys, fundingIntervalMinutes, startMs, endMs);
        if (coverage.Status != CoverageCode.Complete || coverage.Observed != funding.Count || funding.Values.Any(value => !double.IsFinite(value)))
        {
            throw new InvalidDataException("Funding timestamps do not match the instrument cadence in the research window.");
        }

        this.trade = trade.Select(bar => bar.Prices).ToArray();
        this.mark = mark.ToArray();
        this.funding = funding.ToDictionary();
        Instrument = instrument;
        Source = new(trade, warm, new());
        StartMs = startMs;
        EndMs = endMs;
    }

    public long StartMs { get; }
    public long EndMs { get; }
    public InstrumentRules Instrument { get; }
    internal ClosedSeries Source { get; }
    public int FundingRecords => funding.Count;

    public FrozenEntrySignals ReadEntrySignals(ReadOnlySpan<byte> payload, string entryId, int expectedCount)
    {
        var sha = Convert.ToHexStringLower(SHA256.HashData(payload));
        var text = new UTF8Encoding(false, true).GetString(payload).TrimStart('\uFEFF');
        using var csv = new TextFieldParser(new StringReader(text)) { TrimWhiteSpace = false, HasFieldsEnclosedInQuotes = true };
        csv.SetDelimiters(",");
        var header = csv.ReadFields() ?? throw new InvalidDataException("Missing entry-signal CSV header.");
        int Column(string name) => Array.LastIndexOf(header, name) is var index && index >= 0
            ? index : throw new InvalidDataException($"Missing entry-signal field: {name}.");
        var entryColumn = Column("entry_id");
        var timeColumn = Column("signal_close_ms");
        var priceColumn = Column("signal_close_usdt");
        var signals = new SortedSet<long>();
        while (csv.ReadFields() is { } row)
        {
            if (row[entryColumn] != entryId)
            {
                continue;
            }

            var time = long.Parse(row[timeColumn], CultureInfo.InvariantCulture);
            if (time <= StartMs || time > EndMs || !signals.Add(time))
            {
                throw new InvalidDataException($"Duplicate or out-of-period signal for {entryId}: {time}.");
            }

            var delta = time - origin;
            if (delta % PreparedReplay.MinuteMs != 0 || delta <= 0 ||
                trade[(int)(delta / PreparedReplay.MinuteMs - 1)].Close != double.Parse(row[priceColumn], CultureInfo.InvariantCulture))
            {
                throw new InvalidDataException($"Signal reference close differs from market data: {time}.");
            }
        }

        if (signals.Count == 0 || signals.Count != expectedCount)
        {
            throw new InvalidDataException($"Expected {expectedCount} saved signals for {entryId}, got {signals.Count}.");
        }

        return new(entryId, sha, Array.AsReadOnly(signals.ToArray()));
    }

    internal PreparedReplay Prepare(long start, long end, IReadOnlyList<long> signals, ReplayOptions options,
        ReplayActionStreams? actions = null)
    {
        var first = (int)((start - origin) / PreparedReplay.MinuteMs);
        var count = (int)((end - start) / PreparedReplay.MinuteMs);
        return PreparedReplay.FromValidated(trade.AsMemory(first, count), mark.AsMemory(first, count),
            start, end, signals, Instrument, options, funding, actions);
    }
}
