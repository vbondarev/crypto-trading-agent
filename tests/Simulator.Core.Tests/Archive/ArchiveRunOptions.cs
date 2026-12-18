namespace Simulator.Core.Tests.Archive;

internal sealed record ArchiveRunOptions(string Profile, string Output, string? Benchmarks, string? Bybit)
{
    public static ArchiveRunOptions Parse(string[] args)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < args.Length; i += 2)
        {
            var key = args[i];
            if (key is not ("--profile" or "--out" or "--benchmarks" or "--bybit") || i + 1 >= args.Length ||
                args[i + 1].StartsWith("--", StringComparison.Ordinal) || !values.TryAdd(key, Path.GetFullPath(args[i + 1])))
            {
                throw new ArgumentException($"Некорректный аргумент {key}. См. --simulator-archive --help.");
            }
        }

        if (!values.TryGetValue("--profile", out var profile) || !values.TryGetValue("--out", out var output))
        {
            throw new ArgumentException("Укажи --profile и --out.");
        }

        return new(profile, output, values.GetValueOrDefault("--benchmarks"), values.GetValueOrDefault("--bybit"));
    }
}
