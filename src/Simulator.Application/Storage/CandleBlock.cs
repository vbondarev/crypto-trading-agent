using System.Collections.Immutable;

namespace Simulator.Application.Storage;

internal sealed record CandleBlock(BlockKey Key, ImmutableArray<CandleVersion> Versions, ImmutableArray<bool> Present, long Weight);
