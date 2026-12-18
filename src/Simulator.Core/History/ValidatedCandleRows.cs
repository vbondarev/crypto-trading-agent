using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Simulator.Core.Replay;

namespace Simulator.Core.History;

internal sealed record ValidatedCandleRows(HistoryBar[] Trade, Candle[] Mark);
