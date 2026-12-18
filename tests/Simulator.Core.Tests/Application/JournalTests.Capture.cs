using Serilog.Core;
using Serilog.Events;

namespace Simulator.Core.Tests.Application;

public sealed partial class JournalTests
{
    private sealed class Capture : ILogEventSink
    {
        public List<LogEvent> Events { get; } = [];

        public void Emit(LogEvent logEvent) => Events.Add(logEvent);
    }
}
