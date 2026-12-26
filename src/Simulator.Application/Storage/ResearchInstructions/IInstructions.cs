namespace Simulator.Application.Storage.ResearchInstructions;

internal interface IInstructions
{
    Task<string> Pin(CancellationToken token = default);

    Task<string> ReadAsync(string hash, CancellationToken token);
}
