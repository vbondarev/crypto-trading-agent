using Incursa.OpenAI.Codex;
using Simulator.Coordinator.Configuration;
using Simulator.Coordinator.Integrations;
using Xunit;

namespace Simulator.Postgres.Tests;

public sealed class CoordinatorModelTests
{
    [Theory]
    [InlineData("synthetic", "medium", true)]
    [InlineData("synthetic", "low", true)]
    [InlineData("synthetic", "high", false)]
    [InlineData("other", "medium", false)]
    public void RequiresExactChoiceAndRejectsRerouting(string name, string effort, bool available)
    {
        var choice = new CoordinatorModel(new CodexOptions { CoordinatorModel = name, CoordinatorReasoningEffort = effort });
        var model = new CodexModel
        {
            Model = "synthetic",
            SupportedReasoningEfforts =
            [
                new CodexReasoningEffortOption { ReasoningEffort = CodexReasoningEffort.Medium },
                new CodexReasoningEffortOption { ReasoningEffort = CodexReasoningEffort.Low },
            ],
        };
        Assert.Equal(available, choice.Supports(new CodexModelListResult { Models = [model] }));
        Assert.False(choice.Supports(new CodexModelListResult { Models = [model], NextCursor = "more" }));
        var options = choice.Thread("http://web:8081/mcp/synthetic", "synthetic");
        Assert.Equal(name, options.Model);
        Assert.Equal(choice.Turn.Effort, options.ModelReasoningEffort);
        Assert.True(CoordinatorModel.MatchesThread(null, "created"));
        Assert.True(CoordinatorModel.MatchesThread("created", "created"));
        Assert.False(CoordinatorModel.MatchesThread("created", "other"));
        Assert.False(CoordinatorModel.MatchesThread(null, ""));
        Assert.Equal(name, choice.Turn.Model);
        Assert.Equal(effort, choice.Turn.Effort.ToString()?.ToLowerInvariant());
        Assert.False(choice.Rejected.IsCompleted);
        choice.OnNext(new CodexModelReroutedEvent());
        Assert.True(choice.Rejected.IsCompleted);
    }
}
