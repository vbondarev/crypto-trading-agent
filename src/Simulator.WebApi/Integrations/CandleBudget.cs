using System.Globalization;

namespace Simulator.WebApi.Integrations;

internal sealed class CandleBudget
{
    internal BlockMemory Memory { get; } = new();
    private long limit, initial, reserve;
    internal long Limit => Interlocked.Read(ref limit);

    internal void Update(long available, int percent)
    {
        long next;
        if (available <= 0 || percent is <= 0 or > 100)
        {
            next = 0;
        }
        else if (initial == 0)
        {
            reserve = available / 2;
            next = initial = reserve * percent / 100;
        }
        else if (available < reserve)
        {
            next = Math.Max(0, Limit - (reserve - available));
        }
        else
        {
            next = Math.Min(initial, Limit + Math.Min(initial / 10, (available - reserve) / 2));
        }
        lock (Memory.Gate)
        {
            Interlocked.Exchange(ref limit, next);
            Memory.Trim(next);
        }
    }

    internal static async Task<long> Available(bool inContainer, CancellationToken token)
    {
        var gc = GC.GetGCMemoryInfo();
        var free = gc.TotalAvailableMemoryBytes - GC.GetTotalMemory(false);
        if (gc.HighMemoryLoadThresholdBytes > 0 && gc.MemoryLoadBytes >= gc.HighMemoryLoadThresholdBytes)
        {
            return 0;
        }
        if (!OperatingSystem.IsLinux())
        {
            return gc.MemoryLoadBytes > 0 ? Math.Min(free, gc.HighMemoryLoadThresholdBytes - gc.MemoryLoadBytes) : 0;
        }

        var host = await File.ReadAllLinesAsync("/proc/meminfo", token);
        var line = host.First(x => x.StartsWith("MemAvailable:", StringComparison.Ordinal));
        free = Math.Min(free, long.Parse(line.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1], CultureInfo.InvariantCulture) * 1024);
        const string root = "/sys/fs/cgroup";
        var path = (await File.ReadAllLinesAsync("/proc/self/cgroup", token)).Single(x => x.StartsWith("0::/", StringComparison.Ordinal));
        var folder = new DirectoryInfo(root + path[3..]);
        var bounded = false;
        while (folder.FullName == root || folder.FullName.StartsWith(root + "/", StringComparison.Ordinal))
        {
            var max = (await File.ReadAllTextAsync(Path.Combine(folder.FullName, "memory.max"), token)).Trim();
            if (max != "max")
            {
                var used = await File.ReadAllTextAsync(Path.Combine(folder.FullName, "memory.current"), token);
                free = Math.Min(free, long.Parse(max, CultureInfo.InvariantCulture) - long.Parse(used, CultureInfo.InvariantCulture));
                bounded = true;
            }
            folder = folder.Parent!;
        }
        return !bounded && inContainer ? 0 : free;
    }
}
