namespace Simulator.Application.Storage.Entities;

internal sealed class PageRow
{
    public Guid RunId { get; set; }
    public string FilterKey { get; set; } = null!;
    public string CursorKey { get; set; } = null!;
    public string ResponseBody { get; set; } = null!;
    public string? NextCursor { get; set; }
    public DateTime IssuedAt { get; set; }
}
