using System.Text.Json;
using Simulator.Core.History;

namespace Simulator.Core.Tests.History;

internal sealed record LoadedHistory(HistoricalData Data, JsonElement Instrument, HistoryWindow Window);
