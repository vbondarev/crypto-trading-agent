namespace Simulator.WebApi.Configuration;

internal sealed class CoordinatorOptions
{
    public string Address { get; set; } = "";
    public string TimeoutSeconds { get; set; } = "";
    internal Uri Endpoint { get; set; } = null!;
    internal TimeSpan Timeout { get; set; }
}
