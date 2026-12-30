using System.Text.Json;

namespace Simulator.Postgres.Tests;

// Это самостоятельные входы. Адреса штатных адаптеров обслуживают только обработчики-имитаторы.
internal sealed class SyntheticDirectory(DirectoryInfo root) : IDisposable
{
    internal static string Instructions => JsonSerializer.Serialize(new Dictionary<string, string>
    {
        ["docs/prompts/historical-research/web-api.md"] = "model-marker",
        ["docs/prompts/historical-research/worker.md"] = "worker",
        ["docs/prompts/historical-research/coordinator.md"] = "coordinator",
        ["docs/historical-research/methodology.md"] = "methodology",
    });

    internal static object Instrument(string symbol) => new { exchange = "Bybit", market = "linear", symbol };

    internal string Settings => Path.Combine(root.FullName, "appsettings.json");
    internal string Seed => Path.Combine(root.FullName, "Seed");

    internal Dictionary<string, string> Files() => Tables.ToDictionary(
        table => table, table => Path.Combine(Seed, table + ".json"), StringComparer.Ordinal);

    private static readonly string[] Tables =
        ["coins", "instruments", "news_publishers", "news_channels", "project_sources", "news_directory"];

    internal static async Task ExportAsync(string destination, CancellationToken token)
    {
        if (!Path.IsPathFullyQualified(destination) || Path.Exists(destination))
        {
            throw new InvalidDataException("A new absolute fixture directory is required.");
        }
        var target = new DirectoryInfo(destination);
        for (var item = target.Parent; item != null; item = item.Parent)
        {
            if (!item.Exists || item.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                throw new InvalidDataException("Expected an existing, unlinked fixture parent.");
            }
        }
        // Не перезаписывать файлы даже при одновременном запуске экспортёров.
        var staging = target.Parent!.CreateSubdirectory("research-export-" + Guid.NewGuid().ToString("N"));
        try
        {
            await WriteFilesAsync(staging, false, false, token);
            Directory.Move(staging.FullName, destination);
        }
        catch
        {
            staging.Delete(true);
            throw;
        }
    }

    internal Task WriteAsync(CancellationToken token, bool withoutEther = false, bool macroOnly = false) =>
        WriteFilesAsync(root, withoutEther, macroOnly, token);

    internal static async Task WriteSettingsAsync(string path, CancellationToken token)
    {
        var settings = new
        {
            Postgres = new { Host = "db", Port = 5432, Database = "research" },
            Storage = new { Directory = "/data", Bundle = "/app/bundle.json", Archive = "/archive" },
            Coordinator = new { Address = "http://coordinator:8080", TimeoutSeconds = 5 },
            Codex = new { CoordinatorModel = "synthetic", CoordinatorReasoningEffort = "medium", McpAddress = "http://web:8081", InterruptSeconds = 10, CompletionSeconds = 15 },
            Structure = new { Scales = new[] { "D1", "H4", "H1", "M15" }, Window = 5, Period = 14, Multiplier = 1,
                Depths = new[] { 0.5m, 1, 2, 3, 5 }, Horizons = new[] { 4, 12, 24 },
                BounceDistances = new[] { 0.5m, 1 }, Continuations = new[] { 0.5m, 1 },
                Costs = new[] { new { Miss = 1, FalseSignal = 1 }, new { Miss = 2, FalseSignal = 1 }, new { Miss = 1, FalseSignal = 2 } },
                Reversals = new[] { 0.5m, 1, 2, 3, 5 }, PercentZones = new[] { 0.5m, 1 }, AtrZones = new[] { 0.25m, 0.5m } },
            News = NewsFixture.Limits,
            CandleCache = new { WarmupSymbols = new[] { "BTCUSDT", "ETHUSDT" }, Percent = 25 },
            Research = new { Parallelism = 3, Debug = false },
            ResearchWorker = new { PollMilliseconds = 500 },
            Serilog = new
            {
                MinimumLevel = "Information",
                WriteTo = new { Research = new { Name = "DailyResearch", Args = new
                {
                    directory = "/data/logs", jsonLines = false,
                    outputTemplate = "{Timestamp:O} {Level} {Service:l} OriginalTraceId={OriginalTraceId:l} ResearchId={ResearchId:l} TraceId={TraceId:l} SpanId={SpanId:l} ParentSpanId={ParentSpanId:l} {Message:lj} Version={Version} Generation={Generation} State={State:l} Method={Method:l} Route={Route:l} Status={Status} ElapsedMs={ElapsedMs} Failure={Failure:l} CoordinatorStatus={CoordinatorStatus:l}",
                } } },
            },
        };
        await SaveAsync(path, settings, token);
    }

    private static async Task SaveAsync(string path, object data, CancellationToken token)
    {
        await using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, true);
        await JsonSerializer.SerializeAsync(stream, data, cancellationToken: token);
    }

    private static async Task WriteFilesAsync(DirectoryInfo target, bool withoutEther, bool macroOnly, CancellationToken token)
    {
        var folder = target.CreateSubdirectory("Seed").FullName;
        await File.WriteAllTextAsync(Path.Combine(target.FullName, "bundle.json"), Instructions, token);
        await WriteSettingsAsync(Path.Combine(target.FullName, "appsettings.json"), token);
        Task Write(string table, object rows) => SaveAsync(Path.Combine(folder, table + ".json"),
            new { version = table switch { "coins" => 4, "instruments" or "project_sources" => 2, _ => 1 }, rows }, token);

        await Write("coins", Enumerable.Range(1, 100).Select(n => new
        {
            id = 0 + n,
            symbol = n switch { 1 => "BTC", 2 => "ETH", 3 => "ATOM", _ => $"TEST{n}" },
            name = $"Synthetic {n}",
            network = n switch
            {
                1 => new Dictionary<string, string?> { ["bitcoin"] = null },
                2 => new Dictionary<string, string?> { ["ethereum"] = null },
                3 => new Dictionary<string, string?> { ["cosmos-hub"] = null },
                4 => new Dictionary<string, string?> { ["test-net"] = "Contract-AbC" },
                _ => new Dictionary<string, string?>(),
            },
            instrument = n switch
            {
                1 => Instrument("BTCUSDT"),
                2 when !withoutEther => Instrument("ETHUSDT"),
                3 => Instrument("ATOMUSDT"),
                _ => null,
            },
        }));
        await Write("instruments", new[]
        {
            Instrument("BTCUSDT"),
            Instrument("ETHUSDT"),
            Instrument("ATOMUSDT"),
        });

        var selected = "195 244 26 55 7 1 3 6 100 103 117 21 126 127 92 47 94 80 88 121 172 259 120 227 bea register eurostat bls alfred".Split(' ');
        await Write("news_publishers", selected.Concat(["legacy1", "legacy2", "legacy3"]).Select(id => new
        {
            id, name = id == "195" ? "Synthetic Fed" : "Synthetic " + id,
            category = id switch
            {
                "244" or "80" or "legacy1" or "legacy2" or "legacy3" => "project",
                "bls" or "alfred" or "register" or "195" => "macro",
                _ => "crypto",
            },
            competence = id == "195" ? "release:/newsevents/pressreleases/" : "",
            purpose = id is "117" or "3" ? null : id == "alfred" ? "context" : "primary",
            reserve = id is "117" or "3", selected = !id.StartsWith("legacy", StringComparison.Ordinal),
        }));

        var channels = new List<object>();
        void Channel(string id, string publisher, string format, string url, bool automatic = true,
            string? topic = null, object? parameters = null) => channels.Add(new
            {
                id, publisher, format, url, topic = topic ?? id, enabled = macroOnly ? format is "fred" or "bls2" : publisher is not ("117" or "3"),
                parameters = parameters ?? new { }, automatic, verification = automatic ? "verified" : "origin",
                checked_at = "2024-01-01T00:00:00Z", proof = "synthetic proof", limitations = "synthetic",
            });

        Channel("Bybit", "127", "bybit", NewsFixture.Exchange("Bybit").Url, false, parameters: new { pageSize = 20 });
        Channel("OKX", "126", "okx", NewsFixture.Exchange("OKX").Url, parameters: new { pageSize = 20 });
        Channel("Fed", "195", "rss", NewsFixture.Address("Fed"));
        Channel("FedAll", "195", "rss", "https://www.federalreserve.gov/feeds/all.xml");
        Channel("source-register", "register", "register", "https://www.federalregister.gov/api/v1/documents.json",
            parameters: new { pageSize = 20 });
        Channel("source-244", "244", "html", "https://ethereum.org/example");
        Channel("source-80", "80", "html", "https://tether.io/example");
        Channel("PAYEMS", "alfred", "fred", "https://api.stlouisfed.org/fred/series/observations",
            parameters: new { series = "PAYEMS", agency = "BLS", originFor = "PAYEMS",
                originSeries = "CES0000000001", unit = "thousands of persons" });
        foreach (var version in new[] { 1, 2 })
        {
            var url = $"https://api.bls.gov/publicAPI/v{version}/timeseries/data/";
            Channel($"bls{version}-CPI", "bls", $"bls{version}", url + "CUUR0000SA0",
                topic: "CPI", parameters: new { unit = "index 1982-84=100" });
            Channel($"bls{version}-employment", "bls", $"bls{version}", url + "CES0000000001",
                topic: "employment", parameters: new { unit = "thousands of persons" });
        }
        foreach (var id in selected.Except(["195", "244", "80", "127", "126", "bls", "alfred", "register"]))
        {
            Channel("source-" + id, id, "rss", $"https://example.org/{id}", false);
        }
        Channel("test-a", "7", "rss", "https://example.org/a", false);
        Channel("test-b", "7", "rss", "https://example.org/b", false);
        for (var i = 1; i <= 5; i++)
        {
            Channel("project-" + i, "legacy" + (1 + i % 3), "html", $"https://project.example.org/{i}", false);
        }
        await Write("news_channels", channels);
        await Write("project_sources", Enumerable.Range(1, 6).Select(i =>
        {
            var atom = i <= 3;
            var ether = i > 3 && !withoutEther;
            return new
            {
                symbol = atom ? "ATOMUSDT" : ether ? "ETHUSDT" : "BTCUSDT",
                asset = atom ? "coin:3" : ether ? "coin:2" : "coin:1",
                url = i switch { 6 => "https://ethereum.org/example", 5 => "https://tether.io/example", _ => $"https://project.example.org/{i}" },
                host = i switch { 6 => "ethereum.org", 5 => "tether.io", _ => "project.example.org" },
                format = "html", status = "verified", proof = "synthetic proof",
                channel_id = i switch { 6 => "source-244", 5 => "source-80", _ => "project-" + i },
            };
        }));
        await Write("news_directory", new[] { new { singleton = true } });
    }

    public void Dispose() => root.Delete(true);
}
