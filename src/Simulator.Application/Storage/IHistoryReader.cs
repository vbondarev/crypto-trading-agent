namespace Simulator.Application.Storage;

using Research = Simulator.Application.Studies.Research;

internal interface IHistoryReader
{
    Task<Research> Prepare(Research run, CancellationToken token);
}
