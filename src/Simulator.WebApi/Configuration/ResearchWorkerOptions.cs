namespace Simulator.WebApi.Configuration;

internal sealed class ResearchWorkerOptions
{
    public string PollMilliseconds { get; set; } = "";
    internal TimeSpan Poll { get; set; }
}
