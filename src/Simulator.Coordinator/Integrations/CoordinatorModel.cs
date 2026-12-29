using Incursa.OpenAI.Codex;

namespace Simulator.Coordinator.Integrations;

internal sealed class CoordinatorModel(CodexOptions settings) : IObserver<CodexThreadEvent>
{
    private readonly TaskCompletionSource rejected = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal string Name { get; } = settings.CoordinatorModel;
    internal CodexReasoningEffort Effort { get; } = Enum.Parse<CodexReasoningEffort>(settings.CoordinatorReasoningEffort, true);
    internal CodexTurnOptions Turn => new() { Model = Name, Effort = Effort };
    internal Task Rejected => rejected.Task;

    internal CodexThreadOptions Thread(string url, string bundle) => new()
    {
        Model = Name,
        ModelReasoningEffort = Effort,
        Sandbox = new CodexReadOnlySandboxPolicy(),
        SkipGitRepoCheck = true,
        Config = new CodexConfigObject
        {
            Values = new Dictionary<string, CodexConfigValue>
            {
                ["mcp_servers.research.url"] = new CodexConfigStringValue(url),
                ["mcp_servers.research.tools.context.approval_mode"] = new CodexConfigStringValue("approve"),
                ["mcp_servers.research.tools.market.approval_mode"] = new CodexConfigStringValue("approve"),
                ["mcp_servers.research.tools.events.approval_mode"] = new CodexConfigStringValue("approve"),
                ["mcp_servers.research.tools.technical.approval_mode"] = new CodexConfigStringValue("approve"),
                ["mcp_servers.research.tools.submitTechnical.approval_mode"] = new CodexConfigStringValue("approve"),
                ["mcp_servers.research.tools.statistics.approval_mode"] = new CodexConfigStringValue("approve"),
                ["mcp_servers.research.tools.submitStatistics.approval_mode"] = new CodexConfigStringValue("approve"),
                ["mcp_servers.research.tools.submitEvents.approval_mode"] = new CodexConfigStringValue("approve"),
                ["mcp_servers.research.tools.submitMarket.approval_mode"] = new CodexConfigStringValue("approve"),
                ["mcp_servers.research.tools.progress.approval_mode"] = new CodexConfigStringValue("approve"),
            },
        },
        DeveloperInstructions = "Только рынок и события по web-api.md. Не вызывай внешние инструменты. " + bundle,
    };

    internal static bool MatchesThread(string? expected, string? actual) =>
        !string.IsNullOrWhiteSpace(actual) && (expected == null || expected == actual);

    internal bool Supports(CodexModelListResult catalog)
    {
        // SDK 2.6.0 не принимает cursor. Неполный каталог не доказывает доступность.
        return string.IsNullOrEmpty(catalog.NextCursor) && catalog.Models.Any(m => !m.Hidden && m.Model == Name
            && m.SupportedReasoningEfforts.Any(option => option.ReasoningEffort == Effort));
    }

    public void OnNext(CodexThreadEvent value)
    {
        if (value is CodexModelReroutedEvent)
        {
            rejected.TrySetResult();
        }
    }

    public void OnError(Exception error) => rejected.TrySetResult();
    public void OnCompleted() => rejected.TrySetResult();
}
