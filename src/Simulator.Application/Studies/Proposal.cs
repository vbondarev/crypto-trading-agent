namespace Simulator.Application.Studies;

internal sealed record Proposal(string Title, string Idea, string Basis, string Effect, string Method, string Limits)
{
    internal bool Valid => !new[] { Title, Idea, Basis, Effect, Method, Limits }.Any(string.IsNullOrWhiteSpace);
}
