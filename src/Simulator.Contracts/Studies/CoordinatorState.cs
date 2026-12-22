namespace Simulator.Contracts.Studies;

internal sealed record CoordinatorState(CoordinatorStatus Status, DateTimeOffset? RetryAt = null, Guid? ExpiredProfile = null);
