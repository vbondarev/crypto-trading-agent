using System.Text.Json;
using System.Text.Json.Nodes;
using Analytics.Commands;

namespace Analytics;

public static class Program
{
    private static readonly JsonSerializerOptions output = new() { WriteIndented = true };

    public static int Main(string[] args)
    {
        try
        {
            var result = args switch
            {
                ["indicators", var path, .. var flags] => Indicators.Read(File.ReadAllBytes(path), flags),
                ["handoff", var file] => Handoff.Validate(Read(file)),
                ["verify-context", var file] => Research.VerifyContext(file),
                ["reserve", .. var flags] => Research.Run(flags),
                _ => throw new ArgumentException("Expected indicators, handoff, verify-context or reserve."),
            };
            Console.WriteLine(result.ToJsonString(output));
            if (result["schema_errors"] is JsonArray { Count: > 0 } || result["issues"] is JsonArray { Count: > 0 })
            {
                return 1;
            }

            return result["status"]?.ToString() switch
            {
                null or ResearchState.Available or ResearchState.Prepared or ResearchState.Reserved or ResearchState.Closed or ResearchState.Controls or ResearchState.SharedControl or ResearchState.ContextVerified => 0,
                _ => 1,
            };
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or FormatException or InvalidOperationException
            or UnauthorizedAccessException or JsonException or OverflowException or InvalidDataException or Microsoft.VisualBasic.FileIO.MalformedLineException or KeyNotFoundException)
        {
            Console.Error.WriteLine(JsonSerializer.Serialize(new { status = "ERROR", message = ex.Message }));
            return 2;
        }
    }

    internal static JsonObject Read(string path) => JsonNode.Parse(File.ReadAllText(path),
        documentOptions: new() { AllowDuplicateProperties = false })?.AsObject() ?? throw new JsonException(path);
}
