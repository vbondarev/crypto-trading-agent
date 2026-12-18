using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.VisualBasic.FileIO;
using Simulator.Core.History;
using Simulator.Core.Indicators;
using Simulator.Core.Replay;

namespace Simulator.Core.Exits;

public sealed record FrozenEntrySignals(string EntryId, string Sha256, IReadOnlyList<long> Times);
