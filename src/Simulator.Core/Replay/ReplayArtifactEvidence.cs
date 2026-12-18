using System.Text.Json;

namespace Simulator.Core.Replay;

public sealed record ReplayArtifactEvidence(JsonElement Configuration, string ConfigurationSha256,
    IReadOnlyDictionary<string, string> SourceSha256, IReadOnlyDictionary<string, string> InputsSha256,
    IReadOnlyList<string> Limitations);
