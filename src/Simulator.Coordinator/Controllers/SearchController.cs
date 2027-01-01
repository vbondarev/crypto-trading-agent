using Incursa.OpenAI.Codex;
using Microsoft.AspNetCore.Mvc;

namespace Simulator.Coordinator.Controllers;

[ApiController]
[Route("search")]
internal sealed class SearchController(ProfileDirectory profiles, CodexOptions options) : ControllerBase
{
    [HttpPost]
    public async Task<IActionResult> Ask(SearchTurn input, CancellationToken token)
    {
        if (options.Simulated)
        {
            return StatusCode(503);
        }
        var profile = await profiles.Restore(input.Profile, input.Owner, token);
        if (profile == null || await profile.Identity(token) != input.Owner)
        {
            return Unauthorized();
        }
        var client = profile.Client;
        var model = new CoordinatorModel(options);
        if (!model.Supports(await client.ListModelsAsync(new CodexModelListOptions(), token)))
        {
            return StatusCode(503);
        }
        // Каждый ход получает только контекст своего задания. Нет MCP координатора.
        var thread = await client.StartThreadAsync(new CodexThreadOptions
        {
            Model = model.Name,
            ModelReasoningEffort = model.Effort,
            Sandbox = new CodexReadOnlySandboxPolicy(),
            SkipGitRepoCheck = true,
            DeveloperInstructions = input.Instructions,
        }, token);
        var turn = await thread.StartTurnAsync(input.Context, model.Turn, token);
        try
        {
            var result = await turn.RunToResultAsync(token);
            return result.TerminalState == CodexTurnTerminalState.Completed && result.ThreadId == thread.Id &&
                result.TurnId == turn.Id && result.FinalResponseComplete && !string.IsNullOrWhiteSpace(result.FinalResponseText)
                ? Content(result.FinalResponseText, "application/json") : StatusCode(502);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            using var timeout = new CancellationTokenSource(options.Interrupt);
            await turn.InterruptAsync(timeout.Token);
            throw;
        }
    }
}
