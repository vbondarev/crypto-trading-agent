using System.Diagnostics;
using Serilog.Events;

namespace Simulator.Application.Diagnostics;

internal sealed partial class ResearchJournal
{
    public Measurement Measure() => new(this);

    // Состояние принадлежит вызову. Вложенные операции и параллельные запросы имеют свои отсчёты.
    internal class Measurement(ResearchJournal journal)
    {
        private readonly long start = journal.clock.GetTimestamp();
        private int finished;

        public void Finish(Operation outcome, Studies.Research? run = null, LogEventLevel level = LogEventLevel.Information,
            string? original = null, string? id = null, string? method = null, string? route = null, int? status = null,
            Exception? error = null, CandleProgress? candles = null, Stopwatch? idle = null,
            Studies.CoordinatorStatus? coordinatorStatus = null, long? budget = null)
        {
            if (Interlocked.Exchange(ref finished, 1) == 0)
            {
                var elapsed = idle?.ElapsedMilliseconds ?? (long)journal.clock.GetElapsedTime(start).TotalMilliseconds;
                journal.Write(outcome, run, level, original, id, method: method, route: route,
                    status: status, elapsed: elapsed, error: error, candles: candles, coordinatorStatus: coordinatorStatus, budget: budget);
            }
        }
    }
}
