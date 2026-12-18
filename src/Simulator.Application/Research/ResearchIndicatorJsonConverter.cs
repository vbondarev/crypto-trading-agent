using System.Text.Json;
using System.Text.Json.Serialization;
using Simulator.Core.Indicators;

namespace Simulator.Application.Research;

internal sealed class ResearchIndicatorJsonConverter : JsonConverter<ResearchIndicator>
{
    public override ResearchIndicator Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var config = JsonSerializer.Deserialize<ResearchIndicatorConfig>(ref reader, options)
            ?? throw new JsonException("Expected a research indicator.");
        var parameters = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (config.Parameters is not null)
        {
            foreach (var (key, value) in config.Parameters)
            {
                parameters.Add(key, ReadParameter(key, value));
            }
        }

        try
        {
            return ResearchIndicator.Create(config.Name, parameters);
        }
        catch (ArgumentException error)
        {
            throw new JsonException(error.Message, error);
        }
    }

    private static object? ReadParameter(string name, JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Null => null,
        JsonValueKind.Number when value.TryGetInt32(out var integer) => (object)integer,
        JsonValueKind.Number => value.GetDouble(),
        _ => throw new JsonException($"Expected a number or null for research indicator parameter '{name}'."),
    };

    public override void Write(Utf8JsonWriter writer, ResearchIndicator value, JsonSerializerOptions options) =>
        throw new NotSupportedException("Backtest configuration loading is read-only.");
}
