namespace Simulator.Application.Studies;

// Публикация описывает одну редакцию. Время наблюдения хранится отдельно от времени издателя.
internal sealed record Publication(string Source, string Url, string Title, string Text, string Author,
    long? Published, string? Asset = null, string? Topic = null, string Phase = "Сообщение", long? Occurred = null, string? Identity = null)
{
    internal sealed record Revision(string Id, Publication Item, long Observed, long Available, string Proof);
    internal sealed record Coverage(string Source, string Status, long? From = null, long? Until = null);
    internal sealed record Batch(Publication[] Items, Coverage Coverage, string[]? Successful = null);
}
