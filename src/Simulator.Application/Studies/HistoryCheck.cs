namespace Simulator.Application.Studies;

internal sealed record HistoryCheck(Guid Attempt, PeriodResult Total, PeriodResult[] Months, PeriodResult[] Seasons);
