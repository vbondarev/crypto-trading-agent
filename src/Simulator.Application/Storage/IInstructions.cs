namespace Simulator.Application.Storage;

internal interface IInstructions
{
    string Pin();

    Task<string> ReadAsync(string hash, CancellationToken token);
}
