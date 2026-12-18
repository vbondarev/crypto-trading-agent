using Simulator.Core.Exits;

namespace Simulator.Application.Research;

public sealed class ExitResearchInputs
{
    private readonly byte[] signalsCsv;

    internal ExitResearchInputs(string symbol, ExitResearchData data, byte[] signalsCsv,
        IReadOnlyDictionary<string, string> sources, string manifestSha256, string signalsSha256)
    {
        Symbol = symbol;
        Data = data;
        this.signalsCsv = signalsCsv;
        Sources = sources;
        ManifestSha256 = manifestSha256;
        SignalsSha256 = signalsSha256;
    }

    public string Symbol { get; }
    public long StartMs => Data.StartMs;
    public long EndMs => Data.EndMs;
    public string ManifestSha256 { get; }
    public string SignalsSha256 { get; }
    internal ExitResearchData Data { get; }
    internal IReadOnlyDictionary<string, string> Sources { get; }

    public FrozenEntrySignals ReadEntrySignals(string entryId, int expectedCount) =>
        Data.ReadEntrySignals(signalsCsv, entryId, expectedCount);

    internal FrozenEntrySignals Verify(FrozenEntrySignals signals)
    {
        var verified = ReadEntrySignals(signals.EntryId, signals.Times.Count);
        if (!string.Equals(verified.Sha256, signals.Sha256, StringComparison.OrdinalIgnoreCase)
            || !verified.Times.SequenceEqual(signals.Times))
        {
            throw new InvalidDataException($"Entry signals for {signals.EntryId} differ from the verified CSV.");
        }

        return verified;
    }
}
