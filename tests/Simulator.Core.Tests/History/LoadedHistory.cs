using System.Text.Json;
using Simulator.Core.History;
using Simulator.Core.Replay;

namespace Simulator.Core.Tests.History;

internal sealed record LoadedHistory(HistoricalData Data, JsonElement Instrument, HistoryWindow Window);
