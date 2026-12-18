using System.Text.Json;
using Simulator.Core.Tests.Fixtures;
using Xunit;

namespace Simulator.Core.Tests.History;

internal static class HistoryComparison
{
    internal static JsonElement Project(HistoryFixture fixture, LoadedHistory loaded) =>
        JsonSerializer.SerializeToElement(new
        {
            loaded.Instrument, fixture.Sources, loaded.Data.Funding, loaded.Data.Warm, loaded.Window,
        }, S01Fixture.Json);

    internal static void Verify(JsonElement expected, JsonElement actual, string path = "history")
    {
        if (expected.ValueKind == actual.ValueKind)
        {
            switch (expected.ValueKind)
            {
                case JsonValueKind.Object:
                    foreach (var field in expected.EnumerateObject())
                    {
                        actual.TryGetProperty(field.Name, out var value);
                        Verify(field.Value, value, $"{path}.{field.Name}");
                    }
                    foreach (var field in actual.EnumerateObject())
                    {
                        if (!expected.TryGetProperty(field.Name, out _))
                        {
                            Verify(default, field.Value, $"{path}.{field.Name}");
                        }
                    }

                    return;
                case JsonValueKind.Array:
                    var left = expected.EnumerateArray();
                    var right = actual.EnumerateArray();
                    var index = 0;
                    while (left.MoveNext() | right.MoveNext())
                    {
                        Verify(left.Current, right.Current, $"{path}[{index++}]");
                    }

                    return;
                case JsonValueKind.Number:
                    if (expected.TryGetInt64(out var integer) && actual.TryGetInt64(out var other))
                    {
                        if (integer == other)
                        {
                            return;
                        }

                        break;
                    }
                    var number = expected.GetDouble();
                    var sum = path.StartsWith("history.warm.", StringComparison.Ordinal)
                        && (path.EndsWith(".volume", StringComparison.Ordinal) || path.EndsWith(".turnover", StringComparison.Ordinal));
                    var tolerance = sum ? Math.Max(1e-12, 1e-12 * Math.Abs(number)) : 0;
                    if (Math.Abs(number - actual.GetDouble()) <= tolerance)
                    {
                        return;
                    }

                    break;
                default:
                    if (JsonElement.DeepEquals(expected, actual))
                    {
                        return;
                    }

                    break;
            }
        }
        static string Show(JsonElement element) =>
            element.ValueKind == JsonValueKind.Undefined ? "<missing>" : element.GetRawText();
        Assert.Fail($"{path}: expected {Show(expected)}, actual {Show(actual)}");
    }
}
