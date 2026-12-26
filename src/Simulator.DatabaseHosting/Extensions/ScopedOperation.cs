namespace Simulator.DatabaseHosting.Extensions;

// Ограничивает время жизни зависимостей одной асинхронной операцией фоновой службы.
internal sealed class ScopedOperation<T>(IServiceScopeFactory scopes) where T : class
{
    internal async Task<TResult> Run<TResult>(Func<T, Task<TResult>> action)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<T>());
    }

    internal async Task Run(Func<T, Task> action)
    {
        await using var scope = scopes.CreateAsyncScope();
        await action(scope.ServiceProvider.GetRequiredService<T>());
    }
}
