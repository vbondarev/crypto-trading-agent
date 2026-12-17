using System.Text.Json;
using Simulator.Core.History;
using Simulator.Core.Replay;

namespace Simulator.Core.Tests.History;

internal sealed record LoadedHistory(HistoricalData Data, JsonElement Instrument, HistoryWindow Window);

internal sealed class HistoryFixture(string path)
{
    private readonly HistoricalReplayManifest manifest = new(path);
    internal long Start => manifest.Start;
    internal long End => manifest.End;
    internal IReadOnlyDictionary<string, string> Sources => manifest.Sources;

    internal Dictionary<string, byte[]> Read() => manifest.ReadSources();

    internal (HistoricalData Data, JsonElement Instrument) Parse(Dictionary<string, byte[]> files) =>
        manifest.ParseSources(files);

    internal HistoryWindow Slice(HistoricalData data) => manifest.Slice(data);

    internal LoadedHistory Load()
    {
        var result = manifest.Load();
        return new(result.Data, result.Instrument, result.Window);
    }
}
