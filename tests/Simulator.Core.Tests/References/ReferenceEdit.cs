using System.Text.Json.Nodes;
using Simulator.Core.Tests.Archive;

namespace Simulator.Core.Tests.References;

internal static class ReferenceEdit
{
    internal static void Prepare(string original, string description, string work, string expectedHash)
    {
        var change = ReferencePackage.Read(description);
        var version = Required(change, "version");
        ReferenceStore.ValidatePin(version, expectedHash);
        if (version == ReferenceCommands.Version)
        {
            throw new InvalidDataException("Для изменения требуется новая версия.");
        }

        var root = Path.Combine(work, "candidate");
        ReferencePackage.Extract(original, expectedHash, root);
        var registry = ReferencePackage.Read(Path.Combine(root, "registry.json"));
        var before = registry.DeepClone().AsObject();
        Apply(registry, change, root, Path.GetDirectoryName(description)!);
        File.WriteAllText(Path.Combine(root, "registry.json"), registry.ToJsonString(ReferencePackage.Json));
        File.WriteAllText(Path.Combine(root, "archives.json"), registry["environment"]!.ToJsonString(ReferencePackage.Json));
        var package = Path.Combine(work, ReferenceStore.Asset(version));
        ReferencePackage.Pack(root, package);
        var sha = ReferencePackage.Hash(package);
        var preview = new JsonObject
        {
            ["base"] = ReferenceCommands.Version,
            ["version"] = version,
            ["sha256"] = sha,
            ["reason"] = change["reason"]?.DeepClone(),
            ["before"] = before["cases"]!.DeepClone(),
            ["after"] = registry["cases"]!.DeepClone(),
            ["files"] = Difference(before["files"]!.AsObject(), registry["files"]!.AsObject()),
            ["groups"] = Difference(before["groups"]!.AsObject(), registry["groups"]!.AsObject()),
        };
        File.WriteAllText(Path.Combine(work, "preview.json"), preview.ToJsonString(ReferencePackage.Json));
        Console.WriteLine($"Предварительная версия {version}, SHA-256 {sha}. Сверь preview.json, обнови тесты и проверь пакет перед выпуском.");
    }

    private static JsonObject Difference(JsonObject before, JsonObject after)
    {
        var diff = new JsonObject();
        foreach (var key in before.Select(p => p.Key).Union(after.Select(p => p.Key), StringComparer.Ordinal))
        {
            if (!JsonNode.DeepEquals(before[key], after[key]))
            {
                diff[key] = new JsonObject { ["before"] = before[key]?.DeepClone(), ["after"] = after[key]?.DeepClone() };
            }
        }

        return diff;
    }

    internal static void Apply(JsonObject registry, JsonObject change, string root, string source)
    {
        var cases = registry["cases"]!.AsArray();
        var groups = registry["groups"]!.AsObject();
        var environment = registry["environment"]!.AsObject();
        var files = registry["files"]!.AsObject();
        var action = Required(change, "action");
        if (action is not ("add" or "replace" or "remove"))
        {
            throw new InvalidDataException("Неверная операция.");
        }

        if (action != "add")
        {
            Required(change, "reason");
            var target = Identity(change["target"]!.AsObject());
            var previous = cases.Single(c => Identity(c!.AsObject()) == target);
            cases.Remove(previous);
        }

        var retained = cases.SelectMany(c => Strings(c!["archive_groups"]!)).ToHashSet(StringComparer.Ordinal);
        var shared = retained.SelectMany(g => Strings(groups[g]!)).ToHashSet(StringComparer.Ordinal);
        var formerFiles = files.Select(item => item.Key).ToArray();
        if (action != "remove")
        {
            var next = change["case"]!.AsObject();
            next.TryAdd("variant", null);
            var id = Identity(next);
            if (cases.Any(c => Identity(c!.AsObject()) == id))
            {
                throw new InvalidDataException("Повтор идентификатора сценария.");
            }

            ValidateInterval(next);
            var requested = Strings(next["archive_groups"]!).ToHashSet(StringComparer.Ordinal);
            var additions = change["groups"]!.AsObject();
            foreach (var (group, definition) in additions)
            {
                if (!requested.Contains(group) || retained.Contains(group) || !group.StartsWith("SIMULATOR_", StringComparison.Ordinal))
                {
                    throw new InvalidDataException("Для изменения общей группы задай отдельную группу.");
                }

                var variable = group.Split('/')[0];
                var folder = Required(definition!, "root");
                ReferencePackage.Resolve(root, folder);
                if (environment[variable] is { } known && known.GetValue<string>() != folder)
                {
                    throw new InvalidDataException("Нельзя менять общий корень.");
                }

                environment[variable] = folder;
                var members = new JsonArray();
                foreach (var (name, entry) in definition!["files"]!.AsObject())
                {
                    var destination = ReferencePackage.Resolve(root, name);
                    if (!name.StartsWith("data/", StringComparison.Ordinal))
                    {
                        throw new InvalidDataException("Файл вне data.");
                    }

                    if (entry is not null)
                    {
                        var input = ReferencePackage.Resolve(source, Required(entry, "source"));
                        ReferencePackage.CheckParents(Path.GetDirectoryName(input)!);
                        if (shared.Contains(name) || File.GetAttributes(input).HasFlag(FileAttributes.ReparsePoint))
                        {
                            throw new InvalidDataException("Ссылка или перезапись общего файла.");
                        }

                        var hash = ReferencePackage.Hash(input);
                        if (hash != Required(entry, "sha256"))
                        {
                            throw new InvalidDataException("Подмена входа или перезапись общего файла.");
                        }

                        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                        File.Copy(input, destination, overwrite: true);
                        files[name] = new JsonObject
                        {
                            ["sha256"] = hash,
                            ["roles"] = new JsonArray(Required(entry, "role")),
                            ["provenance"] = new JsonArray(Required(entry, "provenance")),
                        };
                        shared.Add(name);
                    }
                    else if (!files.ContainsKey(name))
                    {
                        throw new FileNotFoundException(name);
                    }

                    members.Add(name);
                }

                if (members.Count == 0)
                {
                    throw new InvalidDataException("Пустая группа.");
                }

                groups[group] = members;
            }

            if (requested.Count == 0 || requested.Count != next["archive_groups"]!.AsArray().Count || !requested.All(groups.ContainsKey))
            {
                throw new InvalidDataException("Потеряна группа.");
            }

            var inputs = requested.SelectMany(g => Strings(groups[g]!)).ToHashSet(StringComparer.Ordinal);
            foreach (var key in new[] { "report", "settings", "history", "warmup" })
            {
                if (!inputs.Contains(Required(next, key)))
                {
                    throw new InvalidDataException($"Нет подтверждённого входа {key}.");
                }
            }

            cases.Add(next.DeepClone());
            retained.UnionWith(requested);
        }

        foreach (var key in groups.Select(g => g.Key).Except(retained).ToArray())
        {
            groups.Remove(key);
        }

        var variables = retained.Select(g => g.Split('/')[0]).ToHashSet(StringComparer.Ordinal);
        foreach (var key in environment.Select(e => e.Key).Except(variables).ToArray())
        {
            environment.Remove(key);
        }

        var used = retained.SelectMany(g => Strings(groups[g]!)).ToHashSet(StringComparer.Ordinal);
        foreach (var name in formerFiles.Where(name => !used.Contains(name)))
        {
            files.Remove(name);
            File.Delete(ReferencePackage.Resolve(root, name));
        }
    }

    private static void ValidateInterval(JsonObject item)
    {
        Required(item, "market");
        Required(item, "calculation");
        Required(item, "time_zone");
        var period = item["utc_period"]!;
        var start = Utc(Required(period, "start"));
        var end = Utc(Required(period, "end"));
        var references = item["veles_references"]?.AsArray();
        if (end <= start || (item["veles_reference"] is null) == (references is null) ||
            references is { Count: < 2 } || !ValidReports(item, references))
        {
            throw new InvalidDataException("Нужны интервал UTC и источник Veles.");
        }
    }

    private static bool ValidReports(JsonObject item, JsonArray? references)
    {
        var ids = references is null ? [item["veles_reference"]?.ToString()] : references.Select(id => id?.ToString()).ToArray();
        return ids.All(value => long.TryParse(value, out var number) && number > 0) && ids.Distinct().Count() == ids.Length;
    }

    private static DateTimeOffset Utc(string text)
    {
        if ((!text.EndsWith('Z') && !text.EndsWith("+00:00", StringComparison.Ordinal)) ||
            !DateTimeOffset.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, out var value))
        {
            throw new InvalidDataException("Нужно время UTC с явным смещением.");
        }

        return value;
    }

    private static ArchiveCaseId Identity(JsonObject item) => new(Required(item, "test"), item["variant"]?.GetValue<string>());

    private static IEnumerable<string> Strings(JsonNode node) => node.AsArray().Select(v => v!.GetValue<string>());

    private static string Required(JsonNode node, string key) =>
        node[key]?.GetValue<string>() is { } value && !string.IsNullOrWhiteSpace(value)
            ? value : throw new InvalidDataException($"Обязательное поле {key}.");
}
