using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.VisualBasic.FileIO;

namespace Simulator.Core.Veles;

public sealed record VelesJournalRow(DateTimeOffset EntryMsk, DateTimeOffset? FirstFillMsk, DateTimeOffset ExitMsk,
    string Reason, string Grid, string? DisplayedNet);
