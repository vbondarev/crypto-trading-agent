namespace Simulator.Application.Storage.CandleHistory;

internal sealed record PageReservation(Guid Id, long InstrumentId, int Minutes, long StartAt, long EndAt);
