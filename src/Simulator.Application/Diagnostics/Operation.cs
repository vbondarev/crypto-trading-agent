namespace Simulator.Application.Diagnostics;

internal enum Operation
{
    ServiceStarted, ServiceFailed, RequestReceived, RequestFinished, InvalidForm, Conflict, Accepted,
    InvalidRequestKey, InvalidConditions, Restored, PrepareHistory, HistoryReady, CoordinatorRequested, Poll, Transition, Retry, Recovery,
    CodexStarted, CodexFinished, CodexUnavailable, CoordinatorUnavailable, Cancel, McpContext, McpProgress, McpMarket, McpMarketAccepted,
    SignalRSent, HttpSnapshot, SignalRReceived, HttpReceived, Failed, LoggingConfigured,
    CoverageChecked, PageWaiting, PageRequested, PageCommitted, PageIncomplete, PageAvailable,
    CacheFill, CacheFilled, CacheTimeout, CacheMonitorStopped, CacheGap,
    CacheStarted, CacheBudget, CacheUnavailable, CacheSeries, CacheSeriesIncomplete, CacheIncomplete, CacheFinished, CacheCancelled, CacheFailure,
    ReservationExpired, PageTimeout, PageFailed, ReservationCleanupFailed,
}
