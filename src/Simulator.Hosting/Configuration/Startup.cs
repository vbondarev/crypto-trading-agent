namespace Simulator.Hosting.Configuration;

internal static class Startup
{
    internal static async Task RunAsync(Func<Task> run, Func<Exception, string?>? diagnostic = null)
    {
        try
        {
            await run();
        }
        catch (OptionsValidationException error)
        {
            await Console.Error.WriteLineAsync(error.Message);
            Environment.ExitCode = 1;
        }
        catch (InvalidSetting error)
        {
            await Console.Error.WriteLineAsync(error.Message);
            Environment.ExitCode = 1;
        }
        catch (Exception error)
        {
            await Console.Error.WriteLineAsync(diagnostic?.Invoke(error) ?? $"Ошибка запуска приложения ({error.GetType().Name}).");
            Environment.ExitCode = 1;
        }
    }

    internal static async Task RunLoggedAsync(IHost host, Func<ResearchJournal, CancellationToken, Task> run)
    {
        var journal = host.Services.GetRequiredService<ResearchJournal>();
        try
        {
            var token = host.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping;
            await host.Services.GetRequiredService<IAsyncStartupValidator>().ValidateAsync(token);
            await run(journal, token);
        }
        catch (Exception error)
        {
            journal.Write(Operation.ServiceFailed, level: LogEventLevel.Fatal, error: error);
            throw;
        }
    }
}
