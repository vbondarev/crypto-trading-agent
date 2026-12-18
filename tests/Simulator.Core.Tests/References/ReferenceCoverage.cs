using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Simulator.Core.Tests.Archive;

namespace Simulator.Core.Tests.References;

// Изменённый интервал должен проверить его собственный архивный тест даже при повторном использовании идентификатора.
internal static class ReferenceCoverage
{
    internal const string ProfileKey = "SIMULATOR_REFERENCE_PROFILE";
    internal const string ResultKey = "SIMULATOR_REFERENCE_COVERAGE";

    internal static void Record(ArchiveCaseId id, string market, string mode, DateTimeOffset start, DateTimeOffset end,
        IReadOnlyList<string> reports, string reportPath, string settings, string history, string warmup)
    {
        if (Environment.GetEnvironmentVariable(ProfileKey) is not { } root ||
            Environment.GetEnvironmentVariable(ResultKey) is not { } output)
        {
            return;
        }

        var item = Intervals(root).SingleOrDefault(row => Identity(row) == id);
        if (item is null)
        {
            // Прежние сценарии проверяются по исходным закреплённым данным.
            return;
        }
        var period = item["utc_period"]!;
        var expected = item["veles_references"] is JsonArray many
            ? many.Select(node => node!.ToString()).ToArray() : [item["veles_reference"]!.ToString()];
        if (item["market"]!.ToString() != market || item["calculation"]!.ToString() != mode ||
            period["start"]!.GetValue<DateTimeOffset>() != start || period["end"]!.GetValue<DateTimeOffset>() != end ||
            !expected.SequenceEqual(reports) || !Matches("report", reportPath) || !Matches("settings", settings) ||
            !Matches("history", history) || !Matches("warmup", warmup))
        {
            throw new InvalidDataException($"Фактические входы {id} расходятся с новым интервалом.");
        }

        using var receipt = File.Open(Path.Combine(output, Key(id)), FileMode.CreateNew);
        bool Matches(string property, string actual) =>
            Path.GetRelativePath(root, Path.GetFullPath(actual)).Replace('\\', '/') == item[property]!.ToString();
    }

    internal static void Verify(string root, string output)
    {
        foreach (var item in Intervals(root))
        {
            var id = Identity(item);
            if (!File.Exists(Path.Combine(output, Key(id))))
            {
                throw new InvalidDataException($"Тест {id} не подтвердил новые входы.");
            }
        }
    }

    private static IEnumerable<JsonNode> Intervals(string root) =>
        ReferencePackage.Read(Path.Combine(root, "registry.json"))["cases"]!.AsArray()
            .OfType<JsonNode>().Where(row => row["report"] != null);

    private static ArchiveCaseId Identity(JsonNode item) => new(item["test"]!.ToString(), item["variant"]?.ToString());

    private static string Key(ArchiveCaseId id) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id.Test + "\0" + id.Variant)));
}
