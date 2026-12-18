using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Simulator.Core.Replay;
using Simulator.Core.Tests.Fixtures;
using Simulator.Core.Tests.Replay;
using Xunit;

namespace Simulator.Core.Tests.History;

public sealed partial class CandleCacheRegressionTests
{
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
