namespace Simulator.WebApi.Extensions;

internal static class ResearchLookup
{
    internal static async Task<Research?> FindAsync(HttpContext context, string? id)
    {
        var store = context.RequestServices.GetRequiredService<IResearchStore>();
        var request = context.Request;
        return id != null ? await store.Read(id, context.RequestAborted) : HttpMethods.IsPost(request.Method)
                ? await store.FindRequest(ResearchStore.ScopedKey(context.Viewer().Owner!, request.Headers["Idempotency-Key"].ToString()), context.RequestAborted)
                : await store.Latest(context.Viewer().Owner!, context.RequestAborted);
    }
}
