using System.Formats.Tar;
using System.Text.Json.Nodes;
using Xunit;

namespace Simulator.Core.Tests.References;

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
        Reject("valid", name);
    }

    [Theory]
    [InlineData(TarEntryType.SymbolicLink)]
    [InlineData(TarEntryType.HardLink)]
    [InlineData(TarEntryType.Fifo)]
    [InlineData(TarEntryType.Directory)]
    public void RejectsNonRegularEntries(TarEntryType type)
    {
        var entry = new UstarTarEntry(type, "data/special");
        if (type is TarEntryType.SymbolicLink or TarEntryType.HardLink)
        {
            entry.LinkName = "outside";
        }

        RejectTar(Tar(entry));
    }

    [Fact]
    public void RejectsCaseCollision() => Reject("A", "a");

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

    private (string Root, string Package, JsonObject Edit) CreateBase()
    {
        var (registry, edit) = Removal();
        var root = scratch.CreateSubdirectory("base").FullName;
        Directory.CreateDirectory(Path.Combine(root, "data"));
        foreach (var (name, metadata) in registry["files"]!.AsObject())
        {
            var file = Path.Combine(root, name);
            File.WriteAllText(file, name);
            metadata!["sha256"] = ReferencePackage.Hash(file);
        }

        File.WriteAllText(Path.Combine(root, "registry.json"), registry.ToJsonString());
        File.WriteAllText(Path.Combine(root, "archives.json"), registry["environment"]!.ToJsonString());
        var original = Path.Combine(scratch.FullName, ReferenceStore.Asset(ReferenceCommands.Version));
        ReferencePackage.Pack(root, original);
        return (root, original, edit);
    }

    [Fact]
    public void RejectsValidPackageWithWrongHashBeforeExtraction()
    {
        var (_, original, _) = CreateBase();
        var hash = ReferencePackage.Hash(original);
        var rejected = Path.Combine(scratch.FullName, "rejected");
        var wrongHash = (hash[0] == '0' ? "1" : "0") + hash[1..];
        Assert.Throws<InvalidDataException>(() => ReferencePackage.Extract(original, wrongHash, rejected));
        Assert.False(Directory.Exists(rejected));
        ReferencePackage.Extract(original, hash, rejected);
        Assert.True(Directory.Exists(rejected));
    }

    [Theory]
    [InlineData("add", 3)]
    [InlineData("replace", 2)]
    [InlineData("remove", 1)]
    public void PrepareLeavesBaseIntactAndRetainsSharedData(string action, int count)
    {
        var (root, original, edit) = CreateBase();
        var hash = ReferencePackage.Hash(original);
        edit["version"] = "v999-test";
        edit["action"] = action;
        edit["groups"] = new JsonObject();
        edit["case"] = JsonNode.Parse("""
            {"test":"added","archive_groups":["A"],"market":"TEST","calculation":"tick","time_zone":"UTC",
             "utc_period":{"start":"2025-01-01T00:00:00Z","end":"2025-01-02T00:00:00Z"},"veles_reference":3,
             "report":"data/shared","settings":"data/shared","history":"data/shared","warmup":"data/shared"}
            """);
        var description = Path.Combine(scratch.FullName, "change.json");
        File.WriteAllText(description, edit.ToJsonString());
        var work = scratch.CreateSubdirectory("preview").FullName;
        ReferenceEdit.Prepare(original, description, work, hash);
        var preview = ReferencePackage.Read(Path.Combine(work, "preview.json"));
        var result = Path.Combine(scratch.FullName, "result");
        ReferencePackage.Extract(Path.Combine(work, ReferenceStore.Asset("v999-test")),
            preview["sha256"]!.GetValue<string>(), result);
        var cases = ReferencePackage.Read(Path.Combine(result, "registry.json"))["cases"]!.AsArray();
        Assert.Equal(count, cases.Count);
        Assert.Equal(action != "remove", cases.Any(c => c!["test"]!.ToString() == "added"));
        Assert.Equal(action == "add", File.Exists(Path.Combine(result, "data/only")));
        Assert.Equal("data/shared", File.ReadAllText(Path.Combine(result, "data/shared")));
        Assert.Equal(hash, ReferencePackage.Hash(original));
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(Path.Combine(root, "loop"), root);
            Assert.Throws<InvalidDataException>(() => ReferencePackage.Pack(root, original));
        }
    }

    public void Dispose() => scratch.Delete(recursive: true);

    [Fact]
    public void RejectsTruncatedTarAndTrailingData()
    {
        var bytes = Tar(FileEntry("valid"));
        RejectTar(bytes[..^512]);
        RejectTar([.. bytes, 42]);
        bytes[0] ^= 1;
        RejectTar(bytes);
        RejectTar(Tar(new PaxTarEntry(TarEntryType.RegularFile, "data/extended")));
    }

    [Fact]
    public void LimitsCountAndBytesBeforeWritingExcess()
    {
        var bytes = Tar(FileEntry("one"), FileEntry("two"));
        RejectTar(bytes, 1, 1000);
        RejectTar(bytes, 2, 1);
    }

    [Fact]
    public void RejectsWrongFormatTruncationAndExcessOutput()
    {
        var path = Path.Combine(scratch.FullName, "bad.tar.xz");
        var root = Path.Combine(scratch.FullName, "result");
        File.WriteAllBytes(path, [80, 75, 5, 6, .. new byte[18]]);
        void Fail()
        {
            Assert.Throws<InvalidDataException>(() => ReferencePackage.Extract(path, ReferencePackage.Hash(path), root));
            Assert.False(Directory.Exists(root));
        }

        Fail();
        using var encoded = new MemoryStream();
        ReferenceXz.Transform(new MemoryStream(Tar(FileEntry("data/only"))), encoded, false);
        encoded.Position = 0;
        Assert.Throws<InvalidDataException>(() => ReferenceXz.Transform(encoded, Stream.Null, true, limit: 32));
        File.WriteAllBytes(path, encoded.ToArray()[..^1]);
        Fail();
        File.WriteAllBytes(path, encoded.ToArray());
        Assert.Throws<FileNotFoundException>(() => ReferencePackage.Extract(path, ReferencePackage.Hash(path), root));
        Assert.False(Directory.Exists(root));
    }

    private static UstarTarEntry FileEntry(string name) =>
        new(TarEntryType.RegularFile, name) { DataStream = new MemoryStream([1, 2, 3]) };

    private static byte[] Tar(params TarEntry[] entries)
    {
        using var bytes = new MemoryStream();
        using (var writer = new TarWriter(bytes, TarEntryFormat.Ustar, leaveOpen: true))
        {
            foreach (var entry in entries)
            {
                writer.WriteEntry(entry);
            }
        }

        return bytes.ToArray();
    }

    private void Reject(params string[] names) => RejectTar(Tar(names.Select(FileEntry).ToArray()));

    private void RejectTar(byte[] bytes, int count = 100_000, long remaining = 4L << 30)
    {
        var root = Path.Combine(scratch.FullName, Guid.NewGuid().ToString("N"));
        Assert.Throws<InvalidDataException>(() => ReferencePackage.ReadTar(new MemoryStream(bytes), root, count, remaining));
        Assert.False(File.Exists(Path.Combine(scratch.FullName, "outside")));
    }
}
