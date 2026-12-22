using System.Diagnostics;
using Serilog;
using Serilog.Events;
using Simulator.Application.Diagnostics;
using Xunit;

namespace Simulator.Core.Tests.Application;

public sealed partial class JournalTests
{
    [Fact]
    public async Task NestedAndParallelMeasurements()
    {
        using var log = new ResearchJournal(new LoggerConfiguration().WriteTo.Sink(capture), clock);
        using var parent = log.Begin(Operation.RequestReceived);
        var outer = log.Measure();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task Child()
        {
            using var span = log.Begin(Operation.PageRequested);
            var child = log.Measure();
            await release.Task;
            child.Finish(Operation.PageCommitted);
            child.Finish(Operation.PageFailed);
        }
        clock.Now = clock.Now.AddMilliseconds(10);
        var task = Child();
        clock.Now = clock.Now.AddMilliseconds(20);
        using (var nested = log.Begin(Operation.CacheStarted))
        {
            var inner = log.Measure();
            clock.Now = clock.Now.AddMilliseconds(2);
            inner.Finish(Operation.CacheFinished);
        }
        release.SetResult();
        await task;
        clock.Now = clock.Now.AddMilliseconds(3);
        outer.Finish(Operation.RequestFinished, method: "GET", status: 200);
        Assert.Equal([2L, 22L, 35L], capture.Events.Select(x => (long)((ScalarValue)x.Properties["ElapsedMs"]).Value!));
        Assert.All(capture.Events, x => Assert.Equal(parent.TraceId, x.TraceId));
        Assert.Equal(3, capture.Events.Select(x => x.SpanId).Distinct().Count());
        Assert.Equal(parent.SpanId, capture.Events.Last().SpanId);
    }

    [Fact]
    public void TimeoutReportsOnlyIdleInterval()
    {
        using var log = new ResearchJournal(new LoggerConfiguration().WriteTo.Sink(capture), clock);
        var operation = log.Measure();
        var idle = Stopwatch.StartNew();
        clock.Now = clock.Now.AddMinutes(10);
        idle.Restart();
        idle.Stop();
        operation.Finish(Operation.PageTimeout, level: LogEventLevel.Warning, idle: idle);
        var entry = Assert.Single(capture.Events);
        Assert.Equal(LogEventLevel.Warning, entry.Level);
        Assert.Equal(idle.ElapsedMilliseconds, ((ScalarValue)entry.Properties["ElapsedMs"]).Value);
    }
    [Fact]
    public void OneStartAndOutcomeRestoreParentOnFailure()
    {
        using var log = new ResearchJournal(new LoggerConfiguration().MinimumLevel.Debug().WriteTo.Sink(capture), clock);
        using var parent = log.Begin(Operation.Poll);
        Assert.Empty(capture.Events);
        var exception = new IOException("private");
        void Fail()
        {
            using var scope = log.Start(Operation.CacheStarted, level: LogEventLevel.Debug, root: true);
            Assert.NotEqual(parent.TraceId, scope.TraceId);
            scope.Record();
            clock.Now = clock.Now.AddMilliseconds(11);
            scope.Finish(Operation.CacheFailure, level: LogEventLevel.Error, error: exception);
            scope.Finish(Operation.CacheFinished);
            throw exception;
        }

        Assert.Same(exception, Assert.Throws<IOException>(Fail));
        Assert.Same(parent, Activity.Current);
        Assert.Collection(capture.Events,
            start =>
            {
                Assert.Equal("CacheStarted", start.RenderMessage());
                Assert.Equal(LogEventLevel.Debug, start.Level);
                Assert.Null(((ScalarValue)start.Properties["ElapsedMs"]).Value);
            },
            end =>
            {
                Assert.Equal("CacheFailure", end.RenderMessage());
                Assert.Equal(LogEventLevel.Error, end.Level);
                Assert.Equal(11L, ((ScalarValue)end.Properties["ElapsedMs"]).Value);
                Assert.Equal(capture.Events[0].SpanId, end.SpanId);
                Assert.Equal("Storage", ((ScalarValue)end.Properties["Failure"]).Value);
            });
    }

    [Fact]
    public void DeferredStartAndNestedScope()
    {
        using var log = new ResearchJournal(new LoggerConfiguration().WriteTo.Sink(capture), clock);
        using var request = log.Defer(Operation.RequestReceived);
        Assert.Empty(capture.Events);
        clock.Now = clock.Now.AddMilliseconds(5);
        request.Record(method: "GET");
        request.Record(method: "POST");
        using (var child = log.Start(Operation.CacheFill))
        {
            clock.Now = clock.Now.AddMilliseconds(7);
            child.Finish(Operation.CacheFilled);
        }
        using (log.Defer(Operation.SignalRSent))
        {
            // Неуспешная отправка не создаёт запись об успехе.
        }
        request.Finish(Operation.RequestFinished);
        Assert.Equal(4, capture.Events.Count);
        Assert.Equal("GET", ((ScalarValue)capture.Events[0].Properties["Method"]).Value);
        Assert.All(capture.Events, entry => Assert.Equal(request.TraceId, entry.TraceId));
        Assert.Equal(7L, ((ScalarValue)capture.Events[2].Properties["ElapsedMs"]).Value);
        Assert.Equal(12L, ((ScalarValue)capture.Events[3].Properties["ElapsedMs"]).Value);
        Assert.Equal(capture.Events[0].SpanId, capture.Events[3].SpanId);
    }
}
