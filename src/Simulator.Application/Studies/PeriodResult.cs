namespace Simulator.Application.Studies;

internal sealed record PeriodResult(DateTimeOffset Start, DateTimeOffset End, decimal? Net, string? Gap = null,
    decimal? Monthly = null, decimal? Loss = null, int? Trades = null);
