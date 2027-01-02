using System.Text.Json.Serialization;

namespace Simulator.Contracts.Studies;

internal sealed record Research(string Id, Conditions Conditions, string InstructionVersion, long Version)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SearchState { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool HasSearch { get; init; }
    public ComparisonCard? Comparison { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PreviousExposure { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Disclosure? Issued { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ComparisonCard[]? Explorations { get; init; } = [];

    public sealed record Disclosure(long Order, DateTimeOffset Time, int Generation, string Tool, string Request, string? Revision);
    public string? TechnicalDigest { get; init; }
    public string? Conclusion { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StatisticalReview? Statistics { get; init; }
    public string? NewsDigest { get; init; }
    public string? NewsConclusion { get; init; }
    public string? MarketDigest { get; init; }
    public MarketCursor? MarketCursor { get; init; }
    public Preparation? Preparation { get; init; }
    public string? OriginalTraceId { get; init; }
    public string ApiVersion { get; init; } = ResearchContract.ApiVersion;
    public string MethodologyVersion { get; init; } = "1.1";
    public ResearchStatus State { get; init; } = ResearchStatus.Preparing;
    public bool Active { get; init; } = true;
    public bool Probe { get; init; } = true;
    public string? Reason { get; init; }
    public string? Warning { get; init; }
    public string? DataVersion { get; init; }
    public string? Session { get; init; }
    public int Generation { get; init; } = 1;
    public bool Cancelling { get; init; }
    public bool ContextRead { get; init; }
    public int Sequence { get; init; }
    public string? Action { get; init; }
    public DateTimeOffset? RetryAt { get; init; }
    public DateTimeOffset? Finished { get; init; }
    public int Stage { get; init; } = -1;
    public int? Done { get; init; }
    public int? Total { get; init; }
    public string[] Results { get; init; } = [];

    internal const string ContinueSearch = "Продолжить подбор по локальным правилам";

    // #261 сохранял причину ожидания в Action и в состоянии подбора. Архив не изменяем.
    internal static string? DisplayAction(string? action) => action switch
    {
        "Не подтверждены права на данные Veles" or "Сервисное подключение Veles не настроено" or
        "Операция MCP Veles недоступна" or "Нет связи с MCP Veles" or
        "Неполный ответ или несовместимый формат Veles" => ContinueSearch,
        "Возможности Veles зафиксированы" => "Подготовка подбора",
        _ => action,
    };

    internal Research Snapshot() => this with
    {
        Action = DisplayAction(Action), SearchState = null, Session = null, Statistics = null, Issued = null,
        PreviousExposure = ApiVersion == ResearchContract.ApiVersion ? PreviousExposure : null,
        Explorations = ApiVersion == ResearchContract.ApiVersion ? [] : null,
    };

    public Research Finish(ResearchStatus state, string? reason = null) =>
        this with { Active = false, Cancelling = false, State = state, Reason = reason, Finished = DateTimeOffset.UtcNow, RetryAt = null };

    public object Context() => new
    {
        researchId = Id, Conditions, InstructionVersion, MethodologyVersion, ApiVersion, DataVersion,
        coverage = new { selectionComplete = DataVersion != null, instruments = Instruments(), earlierGaps = Warning },
        availableOperations = new[] { ResearchContract.Context, ResearchContract.Progress, "history", "market", "submitMarket",
            "events", "submitEvents", "technical", "submitTechnical", "statistics", "submitStatistics" },
    };

    public string[] Instruments() => new[] { Conditions.Symbol, "BTCUSDT", "ETHUSDT" }.Distinct().ToArray();
}
