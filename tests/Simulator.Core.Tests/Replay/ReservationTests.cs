using System.Text.Json.Nodes;
using Analytics.Commands;
using Simulator.Core.Tests.Application;
using Xunit;

namespace Simulator.Core.Tests.Replay;

public sealed class ReservationTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory().FullName;
    private readonly JsonObject registry;
    private readonly JsonObject candidate;
    private const string Batch = "batch-001";
    private const string Groups = """{"logic":"OR_OF_AND","groups":[[{"indicator":"A"}],[{"indicator":"B"}]]}""";
    private const string Reverse = """{"logic":"OR_OF_AND","groups":[[{"indicator":"B"}],[{"indicator":"A"}]]}""";

    public ReservationTests()
    {
        foreach (var file in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Examples")))
        {
            File.Copy(file, Local(Path.GetFileName(file)));
        }

        registry = Load(Local("registry.json"));
        candidate = Sample("entry");
        candidate["timeframe_minutes"] = 120;
    }

    public void Dispose() => Directory.Delete(root, true);

    private string Local(string path) => Path.Combine(root, path);
    private string DirectoryFor(string stage, string batch = Batch) => Local($"reservations/{batch}/{stage}");
    private static JsonObject Parse(string text) => JsonNode.Parse(text)!.AsObject();
    private static JsonObject Load(string path) => Parse(File.ReadAllText(path));
    private JsonObject Sample(string stage, int index = 0) => registry["exclusions"]![stage]![index]!["parameters"]!.DeepClone().AsObject();
    private static string Status(JsonObject obj) => obj["status"]!.ToString();
    private JsonObject Run(string command, string batch = Batch) => Research.Run("--root", root, command, "--batch", batch);

    private string[] Args(JsonNode data, string stage, string batch, int iteration, bool control)
    {
        var file = Local($"parameters-{iteration}.json");
        File.WriteAllText(file, data.ToJsonString());
        return ["--root", root, "reserve", "--batch", batch, "--iteration", iteration.ToString(), "--stage", stage,
            "--parameters", file, .. control ? new[] { "--control" } : Array.Empty<string>()];
    }

    private JsonObject Claim(JsonNode data, string stage = "entry", string batch = Batch, bool control = false) =>
        Research.Run(Args(data, stage, batch, 3, control));

    private async Task Race(JsonNode first, JsonNode second, string stage = "entry", string batch = Batch, string? control = null)
    {
        Assert.Equal("PREPARED", Status(Run("start-batch", batch)));
        var results = await Task.WhenAll(new[] { first, second }.Select((item, i) =>
            AnalyticsTests.Command(-1, ["reserve", .. Args(item, stage, batch, i + 2, control != null)])));
        Assert.Equal(results[0]["sha256"]!.ToString(), results[1]["sha256"]!.ToString());
        var files = Directory.GetFiles(DirectoryFor(stage, batch), "*.json");
        if (control != null)
        {
            Assert.Empty(files);
            Assert.All(results, result =>
            {
                Assert.Equal(0, result["exit"]!.GetValue<int>());
                Assert.Equal("SHARED_CONTROL", Status(result));
                Assert.Equal(control, result["control_id"]!.ToString());
                Assert.Equal(Parameters.Digest(Parameters.Normalize(stage, first.AsObject())), result["sha256"]!.ToString());
            });
            return;
        }
        var winner = Assert.Single(results, x => x["exit"]!.GetValue<int>() == 0);
        Assert.Equal("RESERVED", Status(winner));
        Assert.Equal("ALREADY_RESERVED", Status(Assert.Single(results, x => x["exit"]!.GetValue<int>() == 1)));
        Assert.Equal(winner["iteration"]!.ToString(), Load(Assert.Single(files))["iteration"]!.ToString());
    }

    [Fact]
    public void RegistryRejectsAllHistoricalExclusions()
    {
        var hashes = Load(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Exclusions.json"));
        foreach (var (stage, rows) in registry["exclusions"]!.AsObject())
        {
            foreach (var row in rows!.AsArray())
            {
                var result = Claim(row!["parameters"]!, stage);
                Assert.Equal("PERMANENT_EXCLUSION", Status(result));
                Assert.Equal(row["id"]!.ToString(), result["exclusion_id"]!.ToString());
                Assert.Equal(hashes[row["id"]!.ToString()]!.ToString(), result["sha256"]!.ToString());
            }
        }
        Assert.False(Directory.Exists(Local("reservations")));
    }

    [Fact]
    public void ConditionOrderAndNumericSpellingsKeepTheSameSignature()
    {
        Run("start-batch");
        static string Signature(string json) => Parameters.Digest(Parameters.Normalize("entry", Parse(json)));
        const string fraction = "394b9aded4d099fa872d9dc78166b9601d4e45ad913210904bebf120f8e20669";
        Assert.Equal(fraction, Signature("""{"offset_fraction":0.10000000000000001}"""));
        Assert.Equal(fraction, Signature("""{"offset_fraction":0.1}"""));
        Assert.NotEqual(fraction, Signature("""{"offset_fraction":"0.10000000000000001"}"""));
        Assert.Equal("3b1585733508aba014a4cf1895d8bb4fbd2a43168840bb6b439aca1b9693b673", Signature("""{"name":"🚀"}"""));
        var first = Claim(candidate);
        candidate["timeframe_minutes"] = 120.0;
        candidate["conditions"] = new JsonArray(candidate["conditions"]!.AsArray().Reverse().Select(x => x!.DeepClone()).ToArray());
        var second = Claim(candidate);
        Assert.Equal("RESERVED", Status(first));
        Assert.Equal("ALREADY_RESERVED", Status(second));
        Assert.Equal(first["sha256"]!.ToString(), second["sha256"]!.ToString());
        var threshold = Sample("exit", 1);
        threshold["take_profit"]!["minimum_pnl_fraction"] = "0.40%";
        Assert.Equal("PERMANENT_EXCLUSION", Status(Claim(threshold, "exit")));
        threshold["take_profit"]!["minimum_pnl_fraction"] = 0;
        Assert.Equal("RESERVED", Status(Claim(threshold, "exit")));
    }

    [Fact]
    public void InterruptedWriteDoesNotPublishBatchOrClaim()
    {
        Directory.CreateDirectory(DirectoryFor("entry"));
        void Interrupt(string path)
        {
            Assert.Throws<IOException>(() => Research.Publish(path, stream =>
            {
                stream.Write("{\"incomplete\":"u8);
                throw new IOException("interrupted");
            }));
            Assert.False(File.Exists(path));
            Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(path)!, "*.tmp"));
        }
        Interrupt(DirectoryFor("controls.json"));
        Run("start-batch");
        var digest = Parameters.Digest(Parameters.Normalize("entry", candidate));
        Interrupt(DirectoryFor($"entry/{digest}.json"));
        Assert.Equal("RESERVED", Status(Claim(candidate)));
        Interrupt(DirectoryFor("closed.json"));
        Assert.Equal("CLOSED", Status(Run("close-batch")));
    }

    [Fact]
    public async Task PermutedFilterGroupsShareOneReservationAndRegistryExclusion()
    {
        var a = Parse(Groups.Replace("""{"indicator":"A"}""", """{"indicator":"A"},{"indicator":"C"}"""));
        var b = Parse(Reverse.Replace("""{"indicator":"A"}""", """{"indicator":"C"},{"indicator":"A"}"""));
        await Race(a, b);
        registry["exclusions"]!["entry"]!.AsArray().Add(new JsonObject { ["id"] = "grouped", ["sources"] = new JsonArray(), ["parameters"] = a });
        File.WriteAllText(Local("registry.json"), registry.ToJsonString());
        Assert.Equal("grouped", Claim(b)["exclusion_id"]!.ToString());
    }

    [Fact]
    public void FilterGroupScheduleMovesWithItsGroup()
    {
        Run("start-batch");
        var a = Parse(Groups);
        var b = Parse(Reverse);
        a["group_schedules"] = new JsonArray(30, 60);
        b["group_schedules"] = new JsonArray(60, 30);
        Assert.Equal("RESERVED", Status(Claim(a)));
        Assert.Equal("ALREADY_RESERVED", Status(Claim(b)));
        b["group_schedules"] = new JsonArray(30, 60);
        Assert.Equal("RESERVED", Status(Claim(b)));
    }

    private string Legacy(JsonObject parameters)
    {
        Run("start-batch");
        var path = DirectoryFor($"entry/{Parameters.Digest(parameters)}.json");
        File.WriteAllText(path, new JsonObject { ["iteration"] = 2, ["parameters"] = parameters }.ToJsonString());
        return path;
    }

    [Fact]
    public void PreviouslyStoredGroupedClaimIsReusedAfterNormalisation()
    {
        var old = Legacy(Parse(Reverse));
        var result = Claim(Parse(Groups));
        Assert.Equal("ALREADY_RESERVED", Status(result));
        Assert.Equal(Path.GetFullPath(old), Path.GetFullPath(Local(result["reservation_file"]!.ToString())));
        Assert.Single(Directory.GetFiles(DirectoryFor("entry")));
    }

    [Fact]
    public void IncompleteLegacyClaimDoesNotBlockUnrelatedGroupedCandidate()
    {
        Run("start-batch");
        var legacy = DirectoryFor($"entry/{new string('a', 64)}.json");
        File.WriteAllText(legacy, "{");
        var result = Claim(Parse(Groups));
        Assert.Equal("RESERVED", Status(result));
        Assert.Equal("{", File.ReadAllText(legacy));
        File.WriteAllText(Local(result["reservation_file"]!.ToString()), "{");
        Assert.Equal("ALREADY_RESERVED", Status(Claim(Parse(Groups))));
    }

    [Fact]
    public void LegacyLookupKeepsBooleanAndNumericParametersDistinct()
    {
        Legacy(Parse(Reverse.Replace("\"indicator\":\"B\"", "\"value\":true")));
        Assert.Equal("RESERVED", Status(Claim(Parse(Groups.Replace("\"indicator\":\"B\"", "\"value\":1")))));
    }

    [Fact]
    public void OrderedGridsKeepDistinctSignatures()
    {
        Run("start-batch");
        var grid = Sample("grid");
        grid["orders"]![0]!["allocation_fraction"] = "0.6";
        grid["orders"]![1]!["allocation_fraction"] = "0.4";
        Assert.Equal("RESERVED", Status(Claim(grid, "grid")));
        grid["orders"] = new JsonArray(grid["orders"]!.AsArray().Reverse().Select(x => x!.DeepClone()).ToArray());
        Assert.Equal("RESERVED", Status(Claim(grid, "grid")));
    }

    [Fact]
    public async Task PreassignedGridCheckDoesNotClaimIt()
    {
        var grid = Sample("grid");
        Assert.Equal("example-grid-1", Research.Check(root, "grid", grid)["exclusion_id"]!.ToString());
        grid["orders"]![1]!["offset_fraction"] = "0.021";
        var file = Local("grid.json");
        File.WriteAllText(file, grid.ToJsonString());
        Assert.Equal("AVAILABLE", Status(await AnalyticsTests.Command(0, "reserve", "--root", root, "check", "--stage", "grid", "--parameters", file)));
        Assert.False(Directory.Exists(Local("reservations")));
    }

    [Fact]
    public void ClosedBatchCannotBeReopened()
    {
        Assert.Equal("BATCH_NOT_PREPARED", Status(Claim(candidate)));
        Run("start-batch");
        Assert.Equal("RESERVED", Status(Claim(candidate)));
        for (var i = 0; i < 2; i++)
        {
            Assert.Equal("CLOSED", Status(Run("close-batch")));
        }

        Assert.Equal("BATCH_CLOSED", Status(Claim(candidate)));
        Assert.Equal("BATCH_CLOSED", Status(Run("start-batch")));
        Run("start-batch", "batch-002");
        Assert.Equal("RESERVED", Status(Claim(candidate, batch: "batch-002")));
    }

    [Fact]
    public async Task TwoProcessesCanOnlyMakeOneReservation()
    {
        for (var i = 1; i <= 20; i++)
        {
            await Race(candidate, candidate, batch: $"batch-{i:000}");
        }
    }

    [Fact]
    public async Task AllSharedControlsAreAvailableToBothProcesses()
    {
        var controls = Load(Local("shared-controls.json"))["controls"]!.AsArray();
        Assert.Equal(new[] { "no-add-custom", "no-add-signal", "baseline-exit-flexible" }, controls.Select(x => x!["id"]!.ToString()));
        foreach (var item in controls)
        {
            var stage = item!["stage"]!.ToString();
            await Race(item["parameters"]!, item["parameters"]!, stage, control: item["id"]!.ToString());
            Assert.Equal("CONTROL_ONLY", Status(Claim(item["parameters"]!, stage)));
            Assert.Equal("CONTROL_NOT_DEFINED", Status(Claim(candidate, control: true)));
        }
    }

    [Fact]
    public void BatchKeepsTheInitialControlSnapshot()
    {
        var path = Local(Run("start-batch")["controls_file"]!.ToString());
        var first = File.ReadAllText(path);
        var template = Load(Local("shared-controls.json"));
        template["controls"]![2]!["parameters"]!["take_profit"]!["offset_fraction"] = "0.016";
        File.WriteAllText(Local("shared-controls.json"), template.ToJsonString());
        Run("start-batch");
        Assert.Equal(first, File.ReadAllText(path));
        Assert.NotEqual(first, File.ReadAllText(Local(Run("start-batch", "batch-002")["controls_file"]!.ToString())));
    }

    [Fact]
    public async Task FixedExitAliasesShareAClaim()
    {
        var a = Load(Local("shared-controls.json"))["controls"]![2]!["parameters"]!;
        a["take_profit"] = Parse("""{"mode":"SIMPLE","price_reference":"POSITION_AVERAGE","offset_fraction":"0.0317"}""");
        var b = a.DeepClone();
        b["take_profit"] = Parse("""{"mode":"SIMPLE","profit_fraction":"3.17%"}""");
        await Race(a, b, "exit");
        a["ordinary_stop"]!["tested_price_formula"] = "last_fill_price * (1 - distance_fraction)";
        Assert.Equal("RESERVED", Status(Claim(a, "exit")));
        b["take_profit"]!["offset_fraction"] = "0.0318";
        Assert.Throws<ArgumentException>(() => Claim(b, "exit"));
    }

    [Fact]
    public void PartialExitAliasAndBreakEvenUseOriginalExclusion()
    {
        var row = registry["exclusions"]!["exit"]!.AsArray().First(x => x!["parameters"]!["take_profit"]?["orders"]?[0]?["profit_fraction"] != null)!;
        var a = row["parameters"]!.DeepClone().AsObject();
        a["take_profit"]!["price_reference"] = "POSITION_AVERAGE";
        foreach (var order in a["take_profit"]!["orders"]!.AsArray())
        {
            order!["offset_fraction"] = order["profit_fraction"]!.DeepClone();
            order.AsObject().Remove("profit_fraction");
        }
        var result = Claim(a, "exit");
        Assert.Equal(row["id"]!.ToString(), result["exclusion_id"]!.ToString());
        a["break_even"] = Parse("""{"basis":"POSITION_AVERAGE","deviation_fraction":"-0.001"}""");
        var b = a.DeepClone().AsObject();
        b["break_even"] = Parse("""{"price_reference":"POSITION_AVERAGE","offset_fraction":"-0.001"}""");
        Assert.True(JsonNode.DeepEquals(Parameters.Normalize("exit", a), Parameters.Normalize("exit", b)));
        b["break_even"]!["offset_fraction"] = "0.001";
        Assert.False(JsonNode.DeepEquals(Parameters.Normalize("exit", a), Parameters.Normalize("exit", b)));
    }

    private string Manifest => Local("shared-context.json");

    [Fact]
    public void VerifiedContextHandsOffAtStageFour()
    {
        var result = Research.VerifyContext(Manifest);
        Assert.Equal("CONTEXT_VERIFIED", Status(result));
        Assert.Equal("4", result["agent_start_stage"]!.ToString());
        Assert.Equal("3", result["verified_artifacts"]!.ToString());
    }

    [Fact]
    public void ChangedFileFailsIntegrityCheck()
    {
        File.WriteAllText(Local("market.md"), "changed");
        Assert.Contains("SHA-256 mismatch", Assert.Throws<InvalidDataException>(() => Research.VerifyContext(Manifest)).Message);
    }

    [Fact]
    public void MissingStageFailsIntegrityCheck()
    {
        var data = Load(Manifest);
        data["artifacts_from_manifest_directory"]!["2_market"] = new JsonArray();
        File.WriteAllText(Manifest, data.ToJsonString());
        Assert.Contains("Missing shared materials", Assert.Throws<InvalidDataException>(() => Research.VerifyContext(Manifest)).Message);
    }
}
