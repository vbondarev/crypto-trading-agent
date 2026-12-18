using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Simulator.Core.Tests.Archive;

internal static partial class ArchiveRunReport
{
    public static IReadOnlyList<ArchiveTestResult> VerifyStrict(XDocument xml, int exitCode, string assembly,
        IReadOnlyList<ArchiveCaseId> expected)
    {
        if (exitCode != 0)
        {
            throw new InvalidDataException($"Строгий запуск xUnit/MTP завершился с кодом {exitCode}.");
        }

        var module = ReadAssembly(xml, assembly);

        var results = new Dictionary<ArchiveCaseId, ArchiveTestResult>();
        var approved = expected.ToHashSet();
        foreach (var item in module.Descendants("test"))
        {
            var id = Identity(item);
            var result = (string?)item.Attribute("result");
            if (!approved.Contains(id) || result != "Pass" || !results.TryAdd(id, new(id.Test, id.Variant, result)))
            {
                throw new InvalidDataException($"Ожидался один Pass для {id}; обнаружен {result ?? "неизвестный результат"} или лишний случай.");
            }
        }

        var missing = expected.Where(id => !results.ContainsKey(id)).ToArray();
        if (missing.Length > 0)
        {
            throw new InvalidDataException($"В XML отсутствуют обязательные случаи: {string.Join(", ", missing)}.");
        }

        return expected.Select(id => results[id]).ToArray();
    }

    public static XElement ReadAssembly(XDocument xml, string assembly)
    {
        var assemblies = xml.Root?.Name == "assemblies" ? xml.Root.Elements("assembly").ToArray() : [];
        var name = assemblies.Length == 1 ? (string?)assemblies[0].Attribute("name") : null;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (name is null || !Path.IsPathFullyQualified(name) || !Path.GetFullPath(name).Equals(assembly, comparison))
        {
            throw new InvalidDataException("XML не относится к проверяемой сборке Simulator.Core.Tests.");
        }

        return assemblies[0];
    }

    public static string Method(XElement item) => $"{(string?)item.Attribute("type")}.{(string?)item.Attribute("method")}";

    private static ArchiveCaseId Identity(XElement item)
    {
        var method = Method(item);
        var name = (string?)item.Attribute("name");
        if (name == method)
        {
            return new(method, null);
        }

        if (name?.StartsWith(method + "(", StringComparison.Ordinal) == true && name.EndsWith(')'))
        {
            var match = FirstArgument().Match(name[(method.Length + 1)..]);
            if (match.Success)
            {
                return new(method, JsonSerializer.Deserialize<string>(match.Groups["value"].Value));
            }
        }

        throw new InvalidDataException($"Не удалось определить вариант xUnit для {method}.");
    }

    // Первый аргумент этих параметризованных тестов определяет архив. Последующие аргументы xUnit может сократить.
    [GeneratedRegex("""^(?:id|name|label): (?<value>"(?:[^"\\]|\\.)*")[,)]""", RegexOptions.CultureInvariant)]
    private static partial Regex FirstArgument();
}
