namespace Simulator.Core.Tests.Archive;

internal readonly record struct ArchiveCaseId(string Test, string? Variant)
{
    public override string ToString() => Variant is null ? Test : $"{Test} ({Variant})";
}
