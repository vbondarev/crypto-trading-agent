namespace Simulator.Core.Tests;

internal readonly record struct ArchiveCaseId(string Test, string? Variant)
{
    public override string ToString() => Variant is null ? Test : $"{Test} ({Variant})";
}
