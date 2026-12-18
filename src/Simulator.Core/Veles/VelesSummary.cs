using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.VisualBasic.FileIO;

namespace Simulator.Core.Veles;

public sealed record VelesSummary(string Url, JsonElement PlatformResults);
