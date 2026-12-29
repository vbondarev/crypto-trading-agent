namespace Simulator.Contracts.Studies;

internal sealed record StatisticalReview(string Id, int Attempt, int Generation, string Key, string State,
    string? Digest = null, string? Payload = null, string? Failure = null)
{
    public string[] Keys { get; init; } = [];
    public string? Verdict { get; init; }
    public string? Submission { get; init; }
}
