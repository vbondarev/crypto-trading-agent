using Analytics;
using Simulator.Core.Tests.Archive;
using Simulator.Core.Tests.Benchmarks;
using Simulator.Core.Tests.References;
using Xunit.MicrosoftTestingPlatform;
using Xunit.Runner.InProc.SystemConsole;

namespace Simulator.Core.Tests;

internal static class Program
{
    public static Task<int> Main(string[] args)
    {
        if (args.FirstOrDefault() == "--references")
        {
            return ReferenceCommands.RunAsync(args[1..]);
        }

        if (args.FirstOrDefault() == "--simulator-benchmarks")
        {
            return SimulatorBenchmarks.RunAsync(args[1..]);
        }

        if (args.FirstOrDefault() == "--simulator-archive")
        {
            return SimulatorArchive.RunAsync(args[1..]);
        }

        if (args.Any(arg => arg is "--server" or "--internal-msbuild-node"))
        {
            return TestPlatformTestFramework.RunAsync(args, SelfRegisteredExtensions.AddSelfRegisteredExtensions);
        }

        return ConsoleRunner.Run(args);
    }
}
