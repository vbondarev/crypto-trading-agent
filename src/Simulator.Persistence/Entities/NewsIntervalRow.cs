namespace Simulator.Persistence.Entities;

internal sealed class NewsIntervalRow
{
    public Guid Revision { get; set; }
    public long FromMs { get; set; }
    public long ToMs { get; set; }
    public long Observed { get; set; }
    public long Expires { get; set; }
    public bool Complete { get; set; }
    public string Reason { get; set; } = null!;
    public int Pages { get; set; }
    public int Items { get; set; }
    public int ReasonBytes { get; set; }
}
