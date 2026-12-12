using System.IO.Compression;
using System.Text.Json.Nodes;
using Xunit;

namespace Simulator.Core.Tests;

public sealed class ReferencePackageTests : IDisposable
{
    private readonly DirectoryInfo scratch = Directory.CreateTempSubdirectory("reference-tests-");

    [Theory]
    [InlineData("../outside")]
    [InlineData("data/../../outside")]
    [InlineData("data\\outside")]
    [InlineData("C:/absolute")]
    [InlineData("/absolute")]
    [InlineData("data/file:stream")]
    [InlineData("data/./file")]
    public void RejectsUnsafeNamesBeforeWriting(string name)
    {
        Reject(("valid", 0), (name, 0));
    }

    [Fact]
    public void RejectsLink() => Reject(("link", unchecked((int)0xA1FF0000)));

    [Fact]
    public void RejectsCaseCollision() => Reject(("A", 0), ("a", 0));

    [Fact]
    public void RejectsCorruptionBeforeExtraction()
    {
        var path = Path.Combine(scratch.FullName, "bad.zip");
        File.WriteAllText(path, "old");
        var expected = ReferencePackage.Hash(path);
        File.AppendAllText(path, "changed");
        var root = Path.Combine(scratch.FullName, "result");
        Assert.Throws<InvalidDataException>(() => ReferencePackage.Extract(path, expected, root));
        Assert.False(Directory.Exists(root));
    }

    [Fact]
    public void ReadPermissionDoesNotAuthorizeReleaseChanges()
    {
        const string repository = """
            {"id":1493948866,"full_name":"vbondarev/crypto-trading-agent-references","visibility":"private",
             "fork":false,"permissions":{"pull":true,"push":false}}
            """;
        ReferenceStore.ValidateAccess(repository, writing: false);
        Assert.Throws<UnauthorizedAccessException>(() => ReferenceStore.ValidateAccess(repository, writing: true));
        Assert.Throws<UnauthorizedAccessException>(() => ReferenceStore.ValidateAccess(
            repository.Replace("private", "public", StringComparison.Ordinal), writing: false));
    }

    [Fact]
    public void DistinguishesMissingReleaseAndAssetFromSubstitutionAndAccessDenial()
    {
        Assert.IsType<FileNotFoundException>(ReferenceStore.Failure("release", "view", "release not found\n"));
        Assert.IsType<IOException>(ReferenceStore.Failure("release", "view", "HTTP 403"));
        const string empty = """{"tagName":"v1","isDraft":false,"assets":[]}""";
        Assert.Throws<FileNotFoundException>(() => ReferenceStore.ValidateRelease(empty, "v1", false));
        Assert.Throws<InvalidDataException>(() => ReferenceStore.ValidateRelease(empty, "v2", false));
        Assert.Throws<InvalidDataException>(() => ReferenceStore.ValidateRelease(empty, "v1", true));
    }

    [Fact]
    public async Task ReaderCannotCreateRelease()
    {
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            new ReferenceStore().PublishAsync(ReferenceCommands.Version, ReferenceCommands.Sha256, "", scratch.FullName));
    }

    [Fact]
    public async Task ApprovalCannotBeReusedForDifferentContent()
    {
        Assert.Equal(1, await ReferenceCommands.RunAsync(["publish", "missing", scratch.FullName, "--approve",
            ReferenceCommands.Version + "@" + new string('0', 64)]));
        Assert.Empty(scratch.EnumerateFileSystemInfos());
    }

    [Fact]
    public void RejectsAmbiguousVersion()
    {
        Assert.Throws<InvalidDataException>(() => ReferenceStore.ValidatePin("latest", ReferenceCommands.Sha256));
        Assert.Throws<InvalidDataException>(() => ReferenceStore.ValidatePin("v1/../v2", ReferenceCommands.Sha256));
    }

    [Fact]
    public void RemovingOneCaseKeepsSharedInputsAndOtherReportLinks()
    {
        var (registry, edit) = Removal();
        var data = Directory.CreateDirectory(Path.Combine(scratch.FullName, "data"));
        File.WriteAllText(Path.Combine(data.FullName, "shared"), "shared");
        File.WriteAllText(Path.Combine(data.FullName, "only"), "only");
        ReferenceEdit.Apply(registry, edit, scratch.FullName, scratch.FullName);
        Assert.True(File.Exists(Path.Combine(data.FullName, "shared")));
        Assert.False(File.Exists(Path.Combine(data.FullName, "only")));
        Assert.Single(registry["groups"]!.AsObject());
        Assert.Single(registry["environment"]!.AsObject());
        Assert.Single(registry["files"]!.AsObject());
        Assert.Equal(2, registry["cases"]![0]!["veles_references"]!.AsArray().Count);
    }

    [Fact]
    public void RemovalRequiresReason()
    {
        var (registry, edit) = Removal();
        edit.Remove("reason");
        Assert.Throws<InvalidDataException>(() => ReferenceEdit.Apply(registry, edit, scratch.FullName, scratch.FullName));
        Assert.Equal(2, registry["cases"]!.AsArray().Count);
    }

    [Fact]
    public void ReusingTestNameDoesNotProveNewInterval()
    {
        File.WriteAllText(Path.Combine(scratch.FullName, "registry.json"),
            """{"cases":[{"test":"same","variant":null,"report":"data/report.json"}]}""");
        Assert.Throws<InvalidDataException>(() => ReferenceCoverage.Verify(scratch.FullName, scratch.FullName));
    }

    private static (JsonObject Registry, JsonObject Edit) Removal() =>
        (JsonNode.Parse("""
        {
          "cases":[
            {"test":"keep","archive_groups":["A"],"veles_references":[1,2]},
            {"test":"drop","archive_groups":["B"]}
          ],
          "groups":{"A":["data/shared"],"B":["data/shared","data/only"]},
          "environment":{"A":"data","B":"data"},
          "files":{"data/shared":{},"data/only":{}}
        }
        """)!.AsObject(),
        JsonNode.Parse("""{"action":"remove","reason":"test","target":{"test":"drop"}}""")!.AsObject());

    public void Dispose() => scratch.Delete(recursive: true);

    private void Reject(params (string Name, int Attributes)[] entries)
    {
        var path = Path.Combine(scratch.FullName, "archive.zip");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            foreach (var (name, attributes) in entries)
            {
                zip.CreateEntry(name).ExternalAttributes = attributes;
            }
        }

        var root = Path.Combine(scratch.FullName, "result");
        Assert.Throws<InvalidDataException>(() => ReferencePackage.Extract(path, ReferencePackage.Hash(path), root));
        Assert.False(Directory.Exists(root));
    }
}
