namespace Simulator.Application.Studies;

internal sealed record SearchBoard(Assignment[] Jobs)
{
    public VelesSnapshot? Catalog { get; init; }
    public string? Evidence { get; init; }
    public string? CatalogKey { get; init; }
    public DateTimeOffset? SnapshotTime { get; init; }
    public string? Gap { get; init; }
    public bool AwaitingAnalyst { get; init; }

    internal static SearchBoard Create(Proposal[] proposals)
    {
        if (proposals.Any(p => p is null || !p.Valid))
        {
            throw new InvalidDataException("Неполное предложение аналитика.");
        }
        return new(proposals.Distinct().Select(p => new Assignment(Guid.NewGuid(), p)).ToArray());
    }

    internal static SearchBoard Read(string json) => System.Text.Json.JsonSerializer.Deserialize<SearchBoard>(json)!;
    internal string Encode() => System.Text.Json.JsonSerializer.Serialize(this);

    internal SearchBoard? Select(IReadOnlySet<Guid> selection)
    {
        if (selection.Count == 0 || !selection.IsSubsetOf(Jobs.Select(j => j.Id)))
        {
            return null;
        }
        return this with { Jobs = Jobs.Select(j => selection.Contains(j.Id) && j.Phase == SearchPhase.Available
            ? j with { Phase = SearchPhase.Queued } : j).ToArray() };
    }

    internal SearchBoard Dispatch(int parallelism)
    {
        var free = parallelism - Jobs.Count(j => j.Phase == SearchPhase.Running);
        return this with { Jobs = Jobs.Select(j => j.Phase == SearchPhase.Queued && free-- > 0
            ? j with { Phase = SearchPhase.Running } : j).ToArray() };
    }

    internal SearchBoard Cancel() => this with { Jobs = Jobs.Select(j => j.Active || j.Phase == SearchPhase.Waiting
        ? j with { Phase = SearchPhase.Cancelled, Pending = null, RetryReservationAt = null, Reason = "Отменено пользователем" } : j).ToArray() };
}
