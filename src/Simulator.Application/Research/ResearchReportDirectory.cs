using System.Text.Json;

namespace Simulator.Application.Research;

internal static class ResearchReportDirectory
{
    internal static JsonSerializerOptions Json { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true,
    };

    internal static void Write(string path, Action<string> write)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var destination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (Path.Exists(destination))
        {
            throw new IOException($"Destination already exists: {destination}");
        }

        var parent = Path.GetDirectoryName(destination)
            ?? throw new ArgumentException("Expected a new output directory.", nameof(path));
        var staging = Path.Combine(parent, $".research-{Guid.NewGuid():N}");
        Directory.CreateDirectory(staging);
        try
        {
            write(staging);
            Directory.Move(staging, destination);
        }
        finally
        {
            if (Directory.Exists(staging))
            {
                Directory.Delete(staging, recursive: true);
            }
        }
    }

    internal static void WriteJson<T>(string directory, string name, T content)
    {
        using var stream = File.Create(Path.Combine(directory, name));
        JsonSerializer.Serialize(stream, content, Json);
    }
}
