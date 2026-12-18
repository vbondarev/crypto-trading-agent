using System.Diagnostics;
using System.Globalization;
using OpenTelemetry;
using OpenTelemetry.Trace;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Serilog.Formatting.Display;

namespace Simulator.Application.Diagnostics;

internal sealed partial class ResearchJournal
{
    private sealed class DailyOutput(string directory, string service, TextWriter console, string template) : ILogEventSink
    {
        private static readonly TimeZoneInfo Moscow = TimeZoneInfo.FindSystemTimeZoneById("Europe/Moscow");
        private readonly Lock gate = new();
        private readonly MessageTemplateTextFormatter formatter = new(template, CultureInfo.InvariantCulture);

        public void Emit(LogEvent logEvent)
        {
            using var text = new StringWriter(CultureInfo.InvariantCulture);
            formatter.Format(logEvent, text);
            var line = text.ToString();
            var day = TimeZoneInfo.ConvertTime(logEvent.Timestamp, Moscow).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            lock (gate)
            {
                console.WriteLine(line);
                Directory.CreateDirectory(directory);
                File.AppendAllText(Path.Combine(directory, $"{service}-{day}.log"), line + Environment.NewLine);
            }
        }
    }
}
