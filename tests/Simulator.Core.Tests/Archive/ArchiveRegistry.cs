using System.Security.Cryptography;
using System.Text.Json;
using Simulator.Core.Tests.Benchmarks;

namespace Simulator.Core.Tests.Archive;

internal sealed class ArchiveRegistry
{
    private static readonly StringComparer paths = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private ArchiveRegistry(Dictionary<string, string> environment, int fileCount)
    {
        Environment = environment;
        FileCount = fileCount;
    }

    public IReadOnlyDictionary<string, string> Environment { get; }

    public int FileCount { get; }

    public static ArchiveRegistry Verify(string profile)
    {
        var registry = BenchmarkInput.ReadJson(Path.Combine(profile, "registry.json"));
        var expectedEnvironment = ReadPaths(registry.GetProperty("environment"), profile);
        var configuredEnvironment = ReadPaths(BenchmarkInput.ReadJson(Path.Combine(profile, "archives.json")), profile);
        if (expectedEnvironment.Count != configuredEnvironment.Count ||
            expectedEnvironment.Any(entry => !configuredEnvironment.TryGetValue(entry.Key, out var path) || !paths.Equals(entry.Value, path)))
        {
            throw new InvalidDataException("Пути запуска в archives.json расходятся с реестром.");
        }

        var declaredGroups = registry.GetProperty("groups").EnumerateObject()
            .ToDictionary(group => group.Name, group => group.Value, StringComparer.Ordinal);
        var cases = new Dictionary<ArchiveCaseId, string[]>();
        var usedGroups = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in registry.GetProperty("cases").EnumerateArray())
        {
            var id = new ArchiveCaseId(item.GetProperty("test").GetString()!, item.GetProperty("variant").GetString());
            var groupNames = item.GetProperty("archive_groups").EnumerateArray().Select(group => group.GetString()!).ToArray();
            if (!cases.TryAdd(id, groupNames) || groupNames.Length == 0 || groupNames.Distinct(StringComparer.Ordinal).Count() != groupNames.Length ||
                !ArchiveProfileCases.RegistryCases.TryGetValue(id, out var current) ||
                !ArchiveProfileCases.HasApprovedVelesMetadata(current, item, groupNames))
            {
                throw new InvalidDataException($"Некорректные данные реестра для {id}.");
            }

            usedGroups.UnionWith(groupNames);
        }

        if (!cases.Keys.ToHashSet().SetEquals(ArchiveProfileCases.RegistryCases.Keys) || !usedGroups.SetEquals(declaredGroups.Keys))
        {
            throw new InvalidDataException("Состав архивных случаев или групп отличается от утверждённого профиля.");
        }

        var files = registry.GetProperty("files").EnumerateObject()
            .ToDictionary(file => Path.GetFullPath(file.Name, profile), file => file.Value, paths);
        var groupedFiles = new HashSet<string>(paths);
        var variables = new HashSet<string>(StringComparer.Ordinal);
        var groupFiles = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var group in declaredGroups)
        {
            var segments = group.Key.Split('/');
            var variable = segments[0];
            if (!variable.StartsWith("SIMULATOR_", StringComparison.Ordinal) || !configuredEnvironment.TryGetValue(variable, out var root))
            {
                throw new InvalidDataException($"Для группы {group.Key} отсутствует настройка архивного входа.");
            }

            variables.Add(variable);
            var names = group.Value.EnumerateArray().Select(file => Path.GetFullPath(file.GetString()!, profile)).ToArray();
            if (names.Length == 0 || names.Distinct(paths).Count() != names.Length)
            {
                throw new InvalidDataException($"Некорректная опись группы {group.Key}.");
            }

            var groupRoot = Path.Join(root, Path.Combine(segments[1..]));
            if (!names.Any(path => IsInside(groupRoot, path)))
            {
                throw new InvalidDataException($"Для группы {group.Key} отсутствуют подтверждённые файлы по настроенному пути.");
            }

            groupedFiles.UnionWith(names);
            groupFiles.Add(group.Key, names);
        }

        if (!variables.SetEquals(configuredEnvironment.Keys) || !groupedFiles.SetEquals(files.Keys))
        {
            throw new InvalidDataException("Опись файлов или настройки окружения расходятся с архивными группами.");
        }

        foreach (var (path, evidence) in files)
        {
            var provenance = evidence.GetProperty("provenance");
            if (provenance.ValueKind != JsonValueKind.Array || provenance.GetArrayLength() == 0 ||
                provenance.EnumerateArray().Any(source => source.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(source.GetString())))
            {
                throw new InvalidDataException($"Не подтверждено происхождение файла {path}.");
            }

            using var stream = File.OpenRead(path);
            var actual = Convert.ToHexStringLower(SHA256.HashData(stream));
            if (!actual.Equals(evidence.GetProperty("sha256").GetString(), StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"Неверный SHA-256 файла {path}.");
            }
        }

        ArchiveInventory.Verify(cases, groupFiles, files, configuredEnvironment);
        return new(configuredEnvironment, files.Count);
    }

    internal static bool IsInside(string directory, string path)
    {
        var relative = Path.GetRelativePath(directory, path);
        return !Path.IsPathRooted(relative) && relative != "." && relative != ".." &&
            !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    private static Dictionary<string, string> ReadPaths(JsonElement map, string profile) => map.EnumerateObject()
        .ToDictionary(entry => entry.Name, entry => Path.GetFullPath(entry.Value.GetString()!, profile), StringComparer.Ordinal);
}
