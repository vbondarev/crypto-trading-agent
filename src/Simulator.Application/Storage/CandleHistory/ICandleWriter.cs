namespace Simulator.Application.Storage.CandleHistory;

internal interface ICandleWriter
{
    Task SaveBars(Minute[] bars, CancellationToken token);
}
