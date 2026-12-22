namespace Simulator.Coordinator.Integrations;

internal interface ISessions
{
    Task InitializeAsync();

    Task<IResult> Handle(string id, int generation, string session, Launch? start, bool stop, bool confirmed = false, CancellationToken token = default);
}
