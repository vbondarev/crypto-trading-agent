using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Simulator.Core.Replay;
using Simulator.Core.Tests.Fixtures;
using Simulator.Core.Tests.Replay;
using Xunit;

namespace Simulator.Core.Tests.History;

public sealed class CandleCacheRegressionTests
{
    [Fact]
    public void ReferenceWireRoundTripsInBothDirectionsAndSupportsTwoWindows()
    {
        using var sample = new CacheSample();
        Assert.True(sample.Manifest.LoadCached(sample.Cache).CandleCacheHit);
        ReplayReuseTests.AssertHistory(sample.Manifest.Load(), sample.Manifest.LoadCached(sample.Cache));
        var inner = new HistoricalReplayManifest(sample.PathFor("inner.json"));
        var slice = inner.LoadCached(sample.Cache);
        Assert.True(slice.CandleCacheHit);
        ReplayReuseTests.AssertHistory(inner.Load(), slice);
        Assert.NotEqual(sample.Manifest.Load().Window.Trade.Length, slice.Window.Trade.Length);

        File.Delete(sample.Binary);
        Assert.False(sample.Manifest.LoadCached(sample.Cache).CandleCacheHit);
        Assert.Equal(sample.ExpectedBytes, File.ReadAllBytes(sample.Binary));
        if (Environment.GetEnvironmentVariable("SIMULATOR_REUSE_WIRE_EXPORT") is { } export)
        {
            File.Copy(sample.Binary, Path.Combine(export, Path.GetFileName(sample.Binary)), overwrite: true);
        }
    }

    [Theory]
    [InlineData("magic")]
    [InlineData("key")]
    [InlineData("body")]
    [InlineData("checksum")]
    [InlineData("length")]
    public void DamagedBinaryIsRebuiltFromVerifiedSources(string damage)
    {
        using var sample = new CacheSample();
        var original = sample.ExpectedBytes;
        byte[] broken;
        if (damage == "length")
        {
            broken = original[..^1];
        }
        else
        {
            broken = original.ToArray();
            var index = damage switch
            {
                "magic" => 0,
                "key" => 8,
                "body" => 48,
                "checksum" => original.Length - 1,
                _ => throw new ArgumentOutOfRangeException(nameof(damage)),
            };
            broken[index] ^= 0x80;
        }
        File.WriteAllBytes(sample.Binary, broken);
        var recovered = sample.Manifest.LoadCached(sample.Cache);
        Assert.False(recovered.CandleCacheHit);
        ReplayReuseTests.AssertHistory(sample.Manifest.Load(), recovered);
        Assert.Equal(original, File.ReadAllBytes(sample.Binary));
    }

    [Fact]
    public void CacheHitStillRejectsTamperedSourceSha()
    {
        using var sample = new CacheSample();
        Assert.True(sample.Manifest.LoadCached(sample.Cache).CandleCacheHit);
        var trade = sample.PathFor("trade.json");
        File.WriteAllBytes(trade, [.. File.ReadAllBytes(trade), 32]);
        Assert.Contains("SHA-256", Assert.Throws<InvalidDataException>(() => sample.Manifest.LoadCached(sample.Cache)).Message);
    }

    [Fact]
    public void CacheKeyIncludesMarketMetadataSourceDigestAndPageOrder()
    {
        using var sample = new CacheSample();
        var baseline = sample.Manifest.Load();
        var path = sample.PathFor("full.json");
        var changed = JsonNode.Parse(File.ReadAllBytes(path))!;
        changed["market"] = JsonNode.Parse(sample.Wire.GetProperty("market").GetRawText());
        HistoricalReplayManifest Save()
        {
            File.WriteAllText(path, changed.ToJsonString());
            return new(path);
        }

        var alternate = Save();
        Assert.False(alternate.LoadCached(sample.Cache).CandleCacheHit);
        Assert.True(File.Exists(Path.Combine(sample.Cache, sample.Wire.GetProperty("keyWithMetadata").GetString() + ".bin")));
        Assert.True(alternate.LoadCached(sample.Cache).CandleCacheHit);
        Assert.Equal(2, Directory.GetFiles(sample.Cache).Length);

        var trade = sample.PathFor("trade.json");
        File.WriteAllBytes(trade, [.. File.ReadAllBytes(trade), 32]);
        var tradePages = changed["data"]!["trade"]!.AsArray();
        tradePages[1]!["sha256"] = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(trade)));
        var newDigest = Save();
        Assert.False(newDigest.LoadCached(sample.Cache).CandleCacheHit);
        var verified = newDigest.LoadCached(sample.Cache);
        Assert.True(verified.CandleCacheHit);
        ReplayReuseTests.AssertHistory(baseline, verified);
        (tradePages[0], tradePages[1]) = (tradePages[1]!.DeepClone(), tradePages[0]!.DeepClone());
        var newOrder = Save();
        Assert.False(newOrder.LoadCached(sample.Cache).CandleCacheHit);
        Assert.True(newOrder.LoadCached(sample.Cache).CandleCacheHit);
        Assert.Equal(4, Directory.GetFiles(sample.Cache).Length);
    }

    [Fact]
    public void UnavailableCacheStillReturnsVerifiedHistory()
    {
        using var sample = new CacheSample();
        var blocked = sample.Manifest.LoadCached(sample.Binary);
        Assert.False(blocked.CandleCacheHit);
        ReplayReuseTests.AssertHistory(sample.Manifest.Load(), blocked);
    }

    private sealed class CacheSample : IDisposable
    {
        private readonly DirectoryInfo temporary = Directory.CreateTempSubdirectory();

        internal CacheSample()
        {
            try
            {
                Wire = TestFixtures.Read(TestFixtures.DirectoryFor("S02.14"), "small.json").GetProperty("wire");
                ExpectedBytes = Convert.FromHexString(Wire.GetProperty("bytesHex").GetString()!);
                Cache = Directory.CreateDirectory(PathFor("cache")).FullName;
                foreach (var file in Directory.GetFiles(TestFixtures.DirectoryFor("S02.02"), "*.json"))
                {
                    File.Copy(file, PathFor(Path.GetFileName(file)));
                }

                Binary = Path.Combine(Cache, Wire.GetProperty("fileName").GetString()!);
                File.WriteAllBytes(Binary, ExpectedBytes);
                Manifest = new(PathFor("full.json"));
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        internal JsonElement Wire { get; }
        internal byte[] ExpectedBytes { get; }
        internal string Cache { get; }
        internal string Binary { get; }
        internal HistoricalReplayManifest Manifest { get; }

        internal string PathFor(string name) => Path.Combine(temporary.FullName, name);
        public void Dispose() => temporary.Delete(recursive: true);
    }
}
