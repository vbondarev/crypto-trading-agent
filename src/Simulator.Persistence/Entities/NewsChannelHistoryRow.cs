namespace Simulator.Persistence.Entities;

internal sealed class NewsChannelHistoryRow
{
    public string Id { get; set; } = null!;
    public string Publisher { get; set; } = null!;
    public string Format { get; set; } = null!;
    public string Url { get; set; } = null!;
    public string Topic { get; set; } = null!;
    public bool Enabled { get; set; }
    public string Parameters { get; set; } = null!;
    public Guid Revision { get; set; }
    public string Verification { get; set; } = null!;
    public DateTime? CheckedAt { get; set; }
    public bool Automatic { get; set; }
    public string? Proof { get; set; }
    public string Limitations { get; set; } = null!;
    public DateTime ArchivedAt { get; set; }
}
