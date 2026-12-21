using Simulator.Core.Tests;
using Xunit.MicrosoftTestingPlatform;
using Xunit.Runner.InProc.SystemConsole;

namespace Simulator.Postgres.Tests;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        if (args is ["--shared-page"])
        {
            return await SharedPageTests.Child();
        }

        if (args is ["--landing-fixture", var mode])
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            try
            {
                await LandingFixture.PrepareAsync(mode, timeout.Token);
                return 0;
            }
            catch (Exception error)
            {
                // Сообщение провайдера и входные данные не включаем в журнал.
                await Console.Error.WriteLineAsync($"Ошибка подготовки Landing ({error.GetType().Name}).");
                return 1;
            }
        }

        return await (args.Any(arg => arg is "--server" or "--internal-msbuild-node")
            ? TestPlatformTestFramework.RunAsync(args, SelfRegisteredExtensions.AddSelfRegisteredExtensions)
            : ConsoleRunner.Run(args));
    }
}
