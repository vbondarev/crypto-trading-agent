using Simulator.Core;

namespace Simulator.WebApi;

public sealed record BacktestRequest(string ManifestPath, string Symbol, DateTimeOffset Start, DateTimeOffset End,
    ReplayOptions Options, SignalStrategy Strategy);

public sealed record BacktestResult(string Symbol, SignalStrategy Strategy, ReplayReport Report,
    IReadOnlyDictionary<string, string> InputSha256)
{
    public DateTimeOffset StartUtc => DateTimeOffset.FromUnixTimeMilliseconds(Report.StartMs);
    public DateTimeOffset EndUtc => DateTimeOffset.FromUnixTimeMilliseconds(Report.EndMs);
}

public sealed class BacktestService
{
    public BacktestResult Run(BacktestRequest request, Action<GridEvent>? observe = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.ManifestPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Symbol);
        ArgumentNullException.ThrowIfNull(request.Options);
        ArgumentNullException.ThrowIfNull(request.Strategy);

        if (request.Start >= request.End || request.Start.UtcTicks % TimeSpan.TicksPerMinute != 0
            || request.End.UtcTicks % TimeSpan.TicksPerMinute != 0)
            throw new ArgumentException($"Expected an ordered window on UTC minute boundaries: [{request.Start:O}, {request.End:O}).",
                nameof(request));

        var start = request.Start.ToUnixTimeMilliseconds();
        var end = request.End.ToUnixTimeMilliseconds();
        var manifest = new HistoricalReplayManifest(request.ManifestPath);
        if (!string.Equals(request.Symbol, manifest.Symbol, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"{request.ManifestPath}: expected market {request.Symbol}, archive market is {manifest.Symbol}.");
        if (start < manifest.Start || end > manifest.End)
            throw new InvalidDataException($"{request.ManifestPath}: requested UTC window [{request.Start.UtcDateTime:O}, {request.End.UtcDateTime:O}) " +
                $"is outside archive window [{DateTimeOffset.FromUnixTimeMilliseconds(manifest.Start):O}, " +
                $"{DateTimeOffset.FromUnixTimeMilliseconds(manifest.End):O}).");

        var history = manifest.Load();
        var dataset = new ReplayDataset(history.Data, start, end, history.Window.Trade[0].Prices.StartMs);
        var schedule = dataset.Schedule(new(manifest.Symbol, start, end, request.Options, request.Strategy));
        var input = schedule.PrepareReplay(dataset);
        var report = ReplayEngine.RunReport(input, options: null, onMinute: null, observe: observe);
        return new(manifest.Symbol, request.Strategy, report, manifest.Sources);
    }
}
