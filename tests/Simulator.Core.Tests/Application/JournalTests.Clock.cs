namespace Simulator.Core.Tests.Application;

public sealed partial class JournalTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 1, 1, 20, 59, 59, TimeSpan.Zero);

        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Now.ToUnixTimeMilliseconds();
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
