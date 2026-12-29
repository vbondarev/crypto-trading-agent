using Simulator.Core.Tests;
using Xunit.MicrosoftTestingPlatform;
using Xunit.Runner.InProc.SystemConsole;

namespace Simulator.Postgres.Tests;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        if (args is ["--synthetic-fixture", var destination])
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await SyntheticDirectory.ExportAsync(destination, timeout.Token);
            return 0;
        }

        if (args is ["--synthetic-default-init"])
        {
            return await DefaultInitTests.InitializeChildAsync();
        }

        if (args is ["--review-feed" or "--review-sample", var format, var reviewedUrl])
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            return await FeedReview.RunAsync(format, reviewedUrl, args[0] == "--review-sample", timeout.Token);
        }

        if (args is ["--news-delivery", var channel, var url, var proof, var seed, var newsSettings])
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(30));
            return await NewsDeliveryProbe.ExecuteAsync(channel, url, proof, seed, newsSettings, timeout.Token);
        }

        if (args is ["--registry-restart"])
        {
            return await StrategyRegistryTests.ChildAsync();
        }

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
