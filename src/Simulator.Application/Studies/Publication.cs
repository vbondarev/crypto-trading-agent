using System.Text.Json.Serialization;

namespace Simulator.Application.Studies;

// Публикация описывает одну редакцию. Время наблюдения хранится отдельно от времени издателя.
internal sealed record Publication(string Source, string Url, string Title, string Text, string Author,
    long? Published, string? Asset = null, string? Topic = null, string Phase = "Сообщение", long? Occurred = null, string? Identity = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Document? Record { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Measurement? Observation { get; init; }

    internal sealed record Document(string? PublishedAs, DateOnly? Effective, string? Replaces, bool Withdrawn);
    internal sealed record Measurement(string Provider, string Agency, string Series, string? OriginSeries,
        DateOnly? Period, string? Unit, decimal Value, DateOnly? Vintage, DateOnly? ValidUntil);
    internal sealed record SeriesMatch(string Vintage, string? Origin, string State);

    // A matching level in a BLS snapshot does not establish an intraday release time.
    internal static SeriesMatch[] Compare(Revision[] revisions, long cutoff)
    {
        var rows = revisions.Where(r => r.Available < cutoff && r.Observed < cutoff && r.Item.Observation != null)
            .DistinctBy(r => r.Id).OrderBy(r => r.Observed).ThenBy(r => r.Id, StringComparer.Ordinal).ToArray();
        var origins = rows.Where(r => r.Item.Observation is { Provider: "BLS", Period: not null, Unit.Length: > 0 })
            .ToLookup(r => (r.Item.Observation!.Agency, r.Item.Observation.Series, r.Item.Observation.Period, r.Item.Observation.Unit));
        return rows.Where(r => r.Item.Observation is { Provider: "ALFRED", Vintage: not null } value &&
            value.Vintage < DateOnly.FromDateTime(DateTimeOffset.FromUnixTimeMilliseconds(cutoff).UtcDateTime))
            .Select(r =>
            {
                var value = r.Item.Observation!;
                var first = origins[(value.Agency, value.OriginSeries ?? "", value.Period, value.Unit)].FirstOrDefault();
                return new SeriesMatch(r.Id, first?.Id, first == null ? "no-origin" :
                    first.Item.Observation!.Value == value.Value ? "same-level" : "different-level");
            }).ToArray();
    }

    internal sealed record Revision(string Id, Publication Item, long Observed, long Available, string Proof);
    internal sealed record Interval(long From, long Until);
    internal sealed record Coverage(string Source, string Status, long? From = null, long? Until = null)
    {
        public Interval[] Windows { get; init; } = [];

        internal bool Contains(long from, long until) => Windows.Length == 0
            ? From <= from && Until >= until
            : Windows.Any(w => w.From <= from && w.Until >= until);
    }
    internal sealed record Batch(Publication[] Items, Coverage Coverage, string[]? Successful = null);
}
