using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using static Analytics.Program;

namespace Analytics.Commands;

public static class Research
{
    private static readonly string[] stages = ["entry", "grid", "exit"];

    public static JsonObject VerifyContext(string file)
    {
        var root = Path.GetDirectoryName(Path.GetFullPath(file))!;
        var bytes = File.ReadAllBytes(file);
        var context = JsonNode.Parse(System.Text.Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF'), documentOptions: new() { AllowDuplicateProperties = false })?.AsObject() ?? throw new JsonException();
        var window = context["window"]?.AsObject() ?? throw new JsonException("Missing window");
        if (context["schema_version"]?.GetValue<int>() != 1 || context["agent_start_stage"]?.GetValue<int>() != 4 ||
            !Regex.IsMatch(context["engine_commit"]?.ToString() ?? "", @"\A[a-f0-9]{40}\z") ||
            !(window["start_ms"]?.GetValue<long>() < window["end_ms"]?.GetValue<long>()))
        {
            throw new InvalidDataException("Invalid research context");
        }

        var artifacts = context["artifacts_from_manifest_directory"];
        int count = 0, manifests = 0;
        foreach (var stage in new[] { "1_protocol", "2_market", "3_technical_and_scenario" })
        {
            if (artifacts?[stage] is not JsonArray { Count: > 0 } entries)
            {
                throw new InvalidDataException($"Missing shared materials for {stage}");
            }

            count += VerifyFiles(root, entries, "path");
        }
        if (context["archive"]?.AsObject() is { } archive)
        {
            manifests = VerifyFiles(Relative(root, archive["root"]), archive["manifests"]?.AsArray() ??
                throw new JsonException("Missing manifests"), "path_from_archive_root");
        }

        return new JsonObject
        {
            ["status"] = ResearchState.ContextVerified, ["agent_start_stage"] = 4,
            ["context_sha256"] = Convert.ToHexStringLower(SHA256.HashData(bytes)),
            ["engine_commit"] = context["engine_commit"]!.DeepClone(), ["window"] = window.DeepClone(),
            ["verified_artifacts"] = count, ["verified_archive_manifests"] = manifests,
        };
    }

    private static string Relative(string root, JsonNode? name)
    {
        var path = name?.GetValue<string>();
        return !string.IsNullOrEmpty(path) && !Path.IsPathRooted(path)
            ? Path.Combine(root, path) : throw new InvalidDataException("Expected relative path");
    }

    private static int VerifyFiles(string directory, JsonArray files, string key)
    {
        foreach (var entry in files)
        {
            var path = Relative(directory, entry?[key]);
            using var input = File.OpenRead(path);
            if (Convert.ToHexStringLower(SHA256.HashData(input)) != entry?["sha256"]?.ToString())
            {
                throw new InvalidDataException($"SHA-256 mismatch: {path}");
            }
        }
        return files.Count;
    }

    public static JsonObject Run(params string[] args)
    {
        Dictionary<string, string> flags = [];
        string? command = null;
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--control")
            {
                flags.Add("control", "true");
            }
            else if (args[i] is "--root" or "--stage" or "--iteration" or "--batch" or "--parameters" && i + 1 < args.Length)
            {
                flags.Add(args[i][2..], args[++i]);
            }
            else if (!args[i].StartsWith('-') && command is null)
            {
                command = args[i];
            }
            else
            {
                throw new ArgumentException("Invalid option");
            }
        }
        var root = flags.GetValueOrDefault("root", Directory.GetCurrentDirectory());
        if (command == "check")
        {
            return Check(root, flags["stage"], Read(flags["parameters"]));
        }

        var batch = flags["batch"];
        if (!Regex.IsMatch(batch, @"\Abatch-[a-z0-9][a-z0-9_-]*\z"))
        {
            throw new ArgumentException("Invalid batch ID");
        }

        var dir = Path.Combine(root, "reservations", batch);
        var closed = Path.Combine(dir, "closed.json");
        var snapshot = Path.Combine(dir, "controls.json");
        var result = new JsonObject { ["batch"] = batch };
        JsonObject Status(string value)
        {
            result["status"] = value;
            return result;
        }

        switch (command)
        {
            case "controls":
                result["schema_version"] = 1;
                result["controls"] = Controls(snapshot)["controls"]!.DeepClone();
                return Status(ResearchState.Controls);
            case "close-batch":
                Publish(closed, new JsonObject { ["batch"] = batch, ["closed_at_utc"] = Now() });
                return Status(ResearchState.Closed);
            case "start-batch":
                if (File.Exists(closed))
                {
                    return Status(ResearchState.BatchClosed);
                }

                var controls = Controls(File.Exists(snapshot) ? snapshot : Path.Combine(root, "shared-controls.json"));
                foreach (var name in stages)
                {
                    Directory.CreateDirectory(Path.Combine(dir, name));
                }

                Publish(snapshot, controls);
                result["controls_file"] = Path.GetRelativePath(root, snapshot).Replace('\\', '/');
                return Status(ResearchState.Prepared);
            case "reserve":
                break;
            default:
                throw new ArgumentException("Unknown command");
        }

        var iteration = int.Parse(flags["iteration"], System.Globalization.CultureInfo.InvariantCulture);
        var stage = flags["stage"];
        if (iteration < 1 || !stages.Contains(stage))
        {
            throw new ArgumentException("Invalid iteration or stage");
        }

        if (File.Exists(closed))
        {
            return Status(ResearchState.BatchClosed);
        }

        var parameters = Parameters.Normalize(stage, Read(flags["parameters"]));
        var digest = Parameters.Digest(parameters);
        result["iteration"] = iteration;
        result["stage"] = stage;
        result["sha256"] = digest;
        var control = flags.ContainsKey("control");
        if (!control && Excluded(root, stage, digest, result))
        {
            return result;
        }

        var folder = Path.Combine(dir, stage);
        if (!Directory.Exists(folder) || !File.Exists(snapshot))
        {
            return Status("BATCH_NOT_PREPARED");
        }

        if (stage != "entry")
        {
            foreach (var row in Controls(snapshot)["controls"]!.AsArray())
            {
                if (row!["stage"]!.ToString() == stage && row["sha256"]!.ToString() == digest)
                {
                    result["control_id"] = row["id"]!.DeepClone();
                    result["parameters"] = parameters;
                    return Status(File.Exists(closed) ? ResearchState.BatchClosed : control ? ResearchState.SharedControl : "CONTROL_ONLY");
                }
            }
        }
        if (control)
        {
            return Status("CONTROL_NOT_DEFINED");
        }

        var path = Path.Combine(folder, digest + ".json");
        var existing = Existing(path, stage, digest, parameters);
        var claim = result.DeepClone().AsObject();
        claim["parameters"] = parameters;
        claim["reserved_at_utc"] = Now();
        var reserved = existing is null && Publish(path, claim);
        result["reservation_file"] = Path.GetRelativePath(root, existing ?? path).Replace('\\', '/');
        return Status(File.Exists(closed) ? ResearchState.BatchClosed : reserved ? ResearchState.Reserved : "ALREADY_RESERVED");
    }

    private static string Now() => DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:sszzz", System.Globalization.CultureInfo.InvariantCulture);

    private static JsonObject Controls(string path)
    {
        var data = Read(path);
        if (data["schema_version"]?.GetValue<int>() != 1 || data["controls"] is not JsonArray items)
        {
            throw new InvalidDataException("Invalid controls");
        }

        HashSet<string> ids = [], hashes = [];
        foreach (var item in items)
        {
            var stage = item?["stage"]?.GetValue<string>();
            if (stage is not ("grid" or "exit") || !ids.Add(item!["id"]?.GetValue<string>() ?? throw new JsonException()))
            {
                throw new InvalidDataException("Invalid shared control");
            }

            var normalized = Parameters.Normalize(stage, item["parameters"]?.AsObject() ?? throw new JsonException());
            var digest = Parameters.Digest(normalized);
            if (!hashes.Add(stage + digest))
            {
                throw new InvalidDataException("Duplicate shared control");
            }

            item["parameters"] = normalized;
            item["sha256"] = digest;
        }
        return data;
    }

    public static JsonObject Check(string root, string stage, JsonObject parameters)
    {
        var digest = Parameters.Digest(Parameters.Normalize(stage, parameters));
        var result = new JsonObject { ["stage"] = stage, ["sha256"] = digest, ["status"] = ResearchState.Available };
        Excluded(root, stage, digest, result);
        return result;
    }

    private static bool Excluded(string root, string stage, string digest, JsonObject result)
    {
        var registry = Read(Path.Combine(root, "registry.json"));
        if (registry["schema_version"]?.GetValue<int>() != 1 || registry["exclusions"]?[stage] is not JsonArray entries)
        {
            throw new InvalidDataException("Invalid registry");
        }

        foreach (var entry in entries)
        {
            if (Parameters.Digest(Parameters.Normalize(stage, entry?["parameters"]?.AsObject() ?? throw new JsonException())) != digest)
            {
                continue;
            }

            result["status"] = "PERMANENT_EXCLUSION";
            result["exclusion_id"] = entry!["id"]?.DeepClone() ?? throw new JsonException("Missing exclusion ID");
            result["sources"] = entry["sources"]?.DeepClone() ?? throw new JsonException("Missing exclusion sources");
            return true;
        }
        return false;
    }

    private static string? Existing(string path, string stage, string digest, JsonObject parameters)
    {
        if (File.Exists(path))
        {
            return path;
        }

        if (parameters.ToJsonString().Contains("OR_OF_AND", StringComparison.Ordinal))
        {
            foreach (var file in Directory.EnumerateFiles(Path.GetDirectoryName(path)!, "*.json"))
            {
                JsonObject? old;
                try { old = Read(file); }
                catch (JsonException) { continue; }
                if (old["parameters"] is JsonObject { Count: > 0 } prior && Parameters.Digest(Parameters.Normalize(stage, prior)) == digest)
                {
                    return file;
                }
            }
        }
        return null;
    }

    private static bool Publish(string path, JsonObject record) => Publish(path, stream => JsonSerializer.Serialize(stream, record));

    [DllImport("libc", EntryPoint = "link", SetLastError = true, CharSet = CharSet.Ansi)]
    private static extern int Link(string source, string destination);

    internal static bool Publish(string path, Action<Stream> write)
    {
        var temp = Path.Combine(Path.GetDirectoryName(path)!, $".pending-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                write(stream);
                stream.Flush(true);
            }
            // В Unix между проверкой и переименованием другой процесс может создать заявку, которую мы перезапишем.
            if (!OperatingSystem.IsWindows())
            {
                if (Link(temp, path) == 0)
                {
                    return true;
                }

                var error = Marshal.GetLastPInvokeError();
                if (error == 17) // EEXIST
                {
                    return false;
                }

                throw new IOException("Atomic link failed", new System.ComponentModel.Win32Exception(error));
            }
            try { File.Move(temp, path, overwrite: false); }
            catch (IOException) when (File.Exists(path)) { return false; }
            return true;
        }
        finally
        {
            File.Delete(temp);
        }
    }
}
