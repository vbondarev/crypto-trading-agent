using System.Text.Json;
using System.Text.Json.Serialization;
using Simulator.Core;

namespace Simulator.WebApi;

public static class BacktestConfigLoader
{
    private const string Format = "simulator-dotnet-backtest";
    private const int Version = 1;

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        Converters =
        {
            new JsonStringEnumConverter(allowIntegerValues: false),
            new ResearchIndicatorJsonConverter(),
        },
    };

    public static BacktestRequest Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var fullPath = Path.GetFullPath(path);
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllBytes(fullPath),
                new JsonDocumentOptions { AllowDuplicateProperties = false });
            var config = ReadTemplate(document.RootElement, fullPath);
            var archive = new HistoricalReplayManifest(fullPath);
            return new(fullPath, archive.Symbol, DateTimeOffset.FromUnixTimeMilliseconds(archive.Start),
                DateTimeOffset.FromUnixTimeMilliseconds(archive.End), config.Options, config.Strategy)
            {
                ServiceFeeModel = config.ServiceFeeModel,
            };
        }
        catch (JsonException error)
        {
            throw new InvalidDataException($"{fullPath}: {error.Path ?? "$"}: {error.Message}", error);
        }
        catch (ArgumentOutOfRangeException error) when (error.ParamName == "milliseconds")
        {
            throw new InvalidDataException($"{fullPath}: period contains an out-of-range Unix timestamp.", error);
        }
    }

    internal static BacktestConfigDocument ReadTemplate(JsonElement root, string path)
    {
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("format", out var format)
            || format.ValueKind != JsonValueKind.String || format.GetString() != Format)
        {
            throw new InvalidDataException($"{path}: format must be '{Format}'.");
        }

        if (!root.TryGetProperty("schema_version", out var version)
            || version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var number) || number != Version)
        {
            throw new InvalidDataException($"{path}: unsupported schema_version; expected {Version}.");
        }

        var config = root.Deserialize<BacktestConfigDocument>(SerializerOptions)!;
        config.ServiceFeeModel?.Validate(path);
        return config;
    }
}
