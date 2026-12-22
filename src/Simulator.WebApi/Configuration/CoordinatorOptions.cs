namespace Simulator.WebApi.Configuration;

internal sealed class CoordinatorOptions
{
    public string Address { get; set; } = string.Empty;
    internal Uri Endpoint => new(Address);
    internal TimeSpan Timeout { get; set; }
}
