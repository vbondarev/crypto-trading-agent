namespace Simulator.Application.Studies;

internal sealed record Assignment(Guid Id, Proposal Proposal, SearchPhase Phase = SearchPhase.Available)
{
    public string? Reason { get; init; }
    public string? Comparison { get; init; }
    public DateTimeOffset? RetryReservationAt { get; init; }
    public string? Pending { get; init; }
    public string? Exclusion { get; init; }
    public bool Offered { get; init; }
    public int Turn { get; init; }
    public HistoryCheck[] History { get; init; } = [];
    [System.Text.Json.Serialization.JsonIgnore]
    internal bool Active => Phase is SearchPhase.Queued or SearchPhase.Running;
}
