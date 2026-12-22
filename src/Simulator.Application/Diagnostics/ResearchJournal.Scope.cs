using System.Diagnostics;
using Serilog.Events;

namespace Simulator.Application.Diagnostics;

internal sealed partial class ResearchJournal
{
    public Scope Start(Operation operation, Studies.Research? run = null, LogEventLevel level = LogEventLevel.Information,
        bool root = false, CandleProgress? candles = null, long? budget = null, Exception? error = null)
    {
        var scope = Defer(operation, root);
        try
        {
            scope.Record(run, level, candles: candles, budget: budget, error: error);
            return scope;
        }
        catch
        {
            scope.Dispose();
            throw;
        }
    }

    // Событие HTTP требует полей из БД. Событие отправки SignalR допустимо только после доставки в транспорт.
    public Scope Defer(Operation operation, bool root = false) => new(this, operation, root);

    internal sealed class Scope : Measurement, IDisposable
    {
        private readonly ResearchJournal journal;
        private readonly Operation operation;
        private readonly Activity? parent;
        private readonly Activity span;
        private int recorded, disposed;

        internal Scope(ResearchJournal journal, Operation operation, bool root) : base(journal)
        {
            this.journal = journal;
            this.operation = operation;
            parent = Activity.Current;
            try
            {
                span = journal.Begin(operation, root);
            }
            catch
            {
                Activity.Current = parent;
                throw;
            }
        }

        public ActivityTraceId TraceId => span.TraceId;

        public void Record(Studies.Research? run = null, LogEventLevel level = LogEventLevel.Information,
            string? original = null, string? id = null, string? method = null, string? route = null,
            CandleProgress? candles = null, long? budget = null, Exception? error = null)
        {
            if (Interlocked.Exchange(ref recorded, 1) == 0)
            {
                journal.Write(operation, run, level, original, id, method: method, route: route,
                    candles: candles, budget: budget, error: error);
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) == 0)
            {
                span.Dispose();
                Activity.Current = parent;
            }
        }
    }
}
