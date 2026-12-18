namespace Simulator.Core.Signals;

internal sealed partial class SignalStageCache
{
    private sealed class Request : IEquatable<Request>
    {
        private readonly object[] key;
        private readonly int hashCode;

        internal Request(SignalStageRules rules, SignalScheduleMode mode, long start, long end, int? legacyMinutes)
        {
            Rules = new(rules.Groups.Select(group => group.ToArray()).ToArray(),
                mode == SignalScheduleMode.PerGroup
                    ? rules.Clocks!.Select(clock => clock with { Intervals = clock.Intervals?.Order().ToArray() }).ToArray()
                    : null);
            var fields = new List<object> { mode, start, end, mode == SignalScheduleMode.LegacyTriggerOnly ? legacyMinutes!.Value : 0 };
            fields.Add(Rules.Groups.Length);
            foreach (var group in Rules.Groups)
            {
                fields.Add(group.Length);
                fields.AddRange(group);
            }
            foreach (var clock in Rules.Clocks ?? [])
            {
                fields.Add(clock.Mode);
                fields.Add(clock.Intervals?.Count ?? -1);
                if (clock.Intervals is { } intervals)
                {
                    foreach (var interval in intervals)
                    {
                        fields.Add(interval);
                    }
                }
            }
            key = fields.ToArray();
            var hash = new HashCode();
            foreach (var item in key)
            {
                hash.Add(item);
            }

            hashCode = hash.ToHashCode();
        }

        internal SignalStageRules Rules { get; }

        public bool Equals(Request? other) => other is not null && key.AsSpan().SequenceEqual(other.key);
        public override bool Equals(object? other) => other is Request request && Equals(request);
        public override int GetHashCode() => hashCode;
    }
}
