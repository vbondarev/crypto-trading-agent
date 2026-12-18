namespace Simulator.Core.Exits;

public sealed record ExitResearchValidation(string Status, IReadOnlyList<string> Reasons)
{
    public string Reason => Reasons[0];
    public bool Passed => Status == ValidationCode.Passed;
}
