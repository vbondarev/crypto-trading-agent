using Serilog.Core;
using Serilog.Formatting.Json;

namespace Simulator.Hosting.Integrations;

internal sealed class JsonOutput(string directory) : ILogEventSink
{
    private readonly JsonFormatter formatter = new();
    private readonly Lock gate = new();

    public void Emit(LogEvent logEvent)
    {
        using var output = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
        formatter.Format(logEvent, output);
        lock (gate)
        {
            File.AppendAllText(Path.Combine(directory, "events.jsonl"), output.ToString());
        }
    }
}
