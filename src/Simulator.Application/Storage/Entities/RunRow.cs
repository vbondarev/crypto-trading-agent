namespace Simulator.Application.Storage.Entities;

internal sealed class RunRow
{
    public Guid Id { get; set; }
    public Guid ProfileId { get; set; }
    public long RunNo { get; set; }
    public long AccountId { get; set; }
    public long InstrumentId { get; set; }
    public long Version { get; set; }
    public long? BaseRevision { get; set; }
    public string RequestKey { get; set; } = null!;
    public string Fingerprint { get; set; } = null!;
    public string Status { get; set; } = null!;
    public string InstructionVersion { get; set; } = null!;
    public string MethodologyVersion { get; set; } = null!;
    public string ApiVersion { get; set; } = null!;
    public string Results { get; set; } = null!;
    public string? OriginalTraceId { get; set; }
    public string? DataVersion { get; set; }
    public string? Preparation { get; set; }
    public string? CoordinatorSessionId { get; set; }
    public string? CurrentAction { get; set; }
    public string? Reason { get; set; }
    public string? Warning { get; set; }
    public string? MarketCursor { get; set; }
    public string? MarketDigest { get; set; }
    public bool Active { get; set; }
    public bool IsProbe { get; set; }
    public bool Cancelling { get; set; }
    public bool ContextRead { get; set; }
    public int Generation { get; set; }
    public int SequenceNo { get; set; }
    public int Stage { get; set; }
    public int? Done { get; set; }
    public int? Total { get; set; }
    public DateTime? RetryAt { get; set; }
    public DateTime? FinishedAt { get; set; }
    public DateTime CreatedAt { get; set; }
}
