namespace Simulator.Application.Storage.CandleHistory;

using Research = Simulator.Contracts.Studies.Research;

internal interface IHistoryReader
{
    Task<Research> Prepare(Research run, CancellationToken token);
}
