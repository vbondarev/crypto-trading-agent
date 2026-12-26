namespace Simulator.Application.Storage.CandleHistory;

using Research = Simulator.Contracts.Studies.Research;

internal interface IHistoryPages
{
    Task<long?> Pinned(string id, string symbol, long from, long to, CancellationToken token = default);

    Task Pin(string id, string symbol, long from, long to, long revision, string digest, CancellationToken token, Research expected);

    Task<List<(long From, long To, long? Revision)>> Parts(string id, string symbol, long from, long to, CancellationToken token = default);

    Task<string?> Page(string run, string filter, string? cursor, bool previous = false, CancellationToken token = default);

    Task RecordPage(string run, string filter, string? cursor, string text, Research expected, CancellationToken token);
}
