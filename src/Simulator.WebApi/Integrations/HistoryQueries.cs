using System.Collections.Concurrent;

namespace Simulator.WebApi.Integrations;

internal sealed class HistoryQueries : ConcurrentDictionary<string, TaskCompletionSource>;
