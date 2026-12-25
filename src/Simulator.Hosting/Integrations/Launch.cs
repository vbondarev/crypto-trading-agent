namespace Simulator.Hosting.Integrations;

internal sealed record Launch(Research Run, string Bundle, string Owner, Guid Profile)
{
    public override string ToString() => $"Launch {Run.Id}/{Run.Generation}";
}
