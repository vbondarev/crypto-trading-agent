namespace Simulator.Hosting.Extensions;

internal static class JournalExtensions
{
    internal const string Header = "X-Research-Trace";

    internal static void UseJournal(this WebApplication app, ResearchJournal journal,
        Func<HttpContext, string?, Task<Research?>>? lookup = null)
    {
        app.Use(async (context, next) =>
        {
            var request = context.Request;
            var route = (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText;
            if (route == null || !(route.StartsWith("api/v1/research", StringComparison.Ordinal) ||
                route.StartsWith("sessions/", StringComparison.Ordinal) || route.StartsWith("/mcp/", StringComparison.Ordinal)))
            {
                await next();
                return;
            }

            using var operation = journal.Defer(Operation.RequestReceived, root: lookup != null);
            var id = request.RouteValues["id"] as string;
            var run = lookup == null ? null : await lookup(context, id);
            var original = lookup == null ? request.Headers[Header].ToString() : run?.OriginalTraceId ?? run?.Id ?? operation.TraceId.ToString();
            if (lookup != null)
            {
                context.Response.Headers[Header] = original;
            }

            operation.Record(run, original: original, id: lookup == null ? id : null,
                method: request.Method, route: route);
            try
            {
                await next();
            }
            finally
            {
                var status = context.Response.StatusCode;
                var outcome = status switch
                {
                    400 or 422 => Operation.InvalidForm,
                    409 => Operation.Conflict,
                    >= 500 => Operation.Failed,
                    _ => Operation.RequestFinished,
                };
                operation.Finish(outcome, context.Items[typeof(Research)] as Research ?? run,
                    status >= 500 ? LogEventLevel.Error : status is 400 or 409 or 422 ? LogEventLevel.Warning : LogEventLevel.Information,
                    original, lookup == null ? id : null, method: request.Method, route: route, status: status);
            }
        });
    }
}
