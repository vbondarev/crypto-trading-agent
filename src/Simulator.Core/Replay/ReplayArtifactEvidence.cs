using System.Globalization;
using System.Text;
using System.Text.Json;
using Simulator.Core.History;
using Simulator.Core.Signals;
using Simulator.Core.Veles;

namespace Simulator.Core.Replay;

public sealed record ReplayArtifactEvidence(JsonElement Configuration, string ConfigurationSha256,
    IReadOnlyDictionary<string, string> SourceSha256, IReadOnlyDictionary<string, string> InputsSha256,
    IReadOnlyList<string> Limitations);
