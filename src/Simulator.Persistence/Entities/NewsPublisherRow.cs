namespace Simulator.Persistence.Entities;

internal sealed class NewsPublisherRow
{
    public string Id { get; set; } = null!;
    public string Name { get; set; } = null!;
    public string Category { get; set; } = null!;
    public string? Purpose { get; set; }
    public string Competence { get; set; } = null!;
    public bool Reserve { get; set; }
    public bool Selected { get; set; }
}
