namespace Simulator.Core.Tests.Benchmarks;

internal sealed record BenchmarkOptions(bool List, string Filter, string Output)
{
    public static BenchmarkOptions Parse(string[] args)
    {
        var list = false;
        var filter = "";
        var output = "simulator-benchmarks.json";
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--list":
                    list = true;
                    break;
                case "--filter":
                    filter = Value(args, ++i);
                    break;
                case "--out":
                    output = Value(args, ++i);
                    break;
                default:
                    throw new ArgumentException($"Неизвестный аргумент {args[i]}. См. --simulator-benchmarks --help.");
            }
        }

        return new(list, filter, output);
    }

    private static string Value(string[] args, int index) =>
        index < args.Length && !args[index].StartsWith("--", StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(args[index])
            ? args[index]
            : throw new ArgumentException($"Не указано значение для {args[index - 1]}.");
}
