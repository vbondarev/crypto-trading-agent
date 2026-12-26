using System.Text.Json.Nodes;

namespace Simulator.Persistence.Seeding;

internal static class SeedRules
{
    private static readonly string[] ChannelIdentity = ["publisher", "format", "url", "topic", "parameters"];
    private static readonly string[] Approval = ["verification", "checked_at", "proof", "automatic", "limitations"];

    internal static bool ResetsChannel(IEnumerable<string> fields) => fields.Intersect(ChannelIdentity).Any();

    internal static bool ResetsPublisher(IEnumerable<string> fields) =>
        fields.Any(f => f is "name" or "category" or "purpose" or "competence");

    // Одна группа Seed — одна команда с точным SET. Пустой SET обозначает вставку.
    internal static long GenerationDelta(string table, string[] fields, int count) => table switch
    {
        "coins" when fields.Length == 0 || fields.Contains("instrument_id") => count,
        "news_publishers" => 1L + (ResetsPublisher(fields) ? count : 0),
        "news_channels" or "project_sources" => 1,
        _ => 0,
    };

    internal static string[] ChannelAssignments(string[] fields) =>
        (ResetsChannel(fields) ? fields.Union(Approval) : fields).Append("revision").ToArray();

    // Отсутствие прямой правки канала означает каскад от издателя.
    // Ревизия назначается при записи, здесь рассчитываем содержимое новой версии.
    internal static JsonObject PredictChannel(JsonObject prior, SeedChange? change)
    {
        var next = prior.DeepClone().AsObject();
        next.Remove("revision");
        if (change != null)
        {
            foreach (var field in change.Fields)
            {
                next[field] = change.Values[field]?.DeepClone();
            }
            if (!ResetsChannel(change.Fields))
            {
                return next;
            }
            next["limitations"] = "Требуется повторная проверка";
        }
        next["verification"] = "pending";
        next["automatic"] = false;
        next["checked_at"] = null;
        next["proof"] = null;
        return next;
    }

    internal static SeedChange? Decide(SeedTable table, JsonObject input, JsonObject? current, JsonObject? previous,
        bool initial)
    {
        var key = SeedJson.Key(table, input);
        if (current == null)
        {
            if (table.Name == "coins" && !initial)
            {
                if (previous != null)
                {
                    return null; // Удалённая вручную монета сохраняет зарезервированный ID.
                }
                throw new InvalidDataException("New coin IDs are assigned by the catalog");
            }
            return new(key, [], input, input);
        }

        var values = input;
        var payload = previous?.DeepClone().AsObject() ?? new JsonObject();
        var fields = new List<string>();
        var coin = table.Name == "coins";
        if (coin && ((current["instrument_id"] != null && input["instrument_id"] != null &&
                !JsonNode.DeepEquals(current["instrument_id"], input["instrument_id"])) ||
            (!JsonNode.DeepEquals(current["symbol"], input["symbol"]) &&
                !JsonNode.DeepEquals(previous?["symbol"], input["symbol"]))) ||
            table.Name == "project_sources" && !JsonNode.DeepEquals(current["asset"], input["asset"]))
        {
            throw new InvalidDataException("Directory identity conflict");
        }

        var channel = table.Name == "news_channels";
        var allowApproval = !channel || CanVerify(input, current, previous);
        foreach (var field in table.Columns.Except(table.Keys))
        {
            if (coin && field == "network")
            {
                var additions = NewNetworks(input["network"]!.AsObject(), current["network"]!.AsObject(),
                    previous?["network"]?.AsObject());
                if (additions.Count != 0)
                {
                    fields.Add(field);
                    values = input.DeepClone().AsObject();
                    values[field] = current[field]!.DeepClone();
                    var baseline = payload[field] ??= new JsonObject();
                    foreach (var (name, value) in additions)
                    {
                        values[field]![name] = value?.DeepClone();
                        baseline[name] = value?.DeepClone();
                    }
                }
                continue;
            }

            // Отсутствие поля в эталоне отличается от применённого JSON null.
            if (previous == null || !previous.TryGetPropertyValue(field, out var prior) ||
                !JsonNode.DeepEquals(current[field], prior) || JsonNode.DeepEquals(input[field], prior) ||
                coin && input[field] == null || !allowApproval && Approval.Contains(field))
            {
                continue;
            }
            fields.Add(field);
            payload[field] = input[field]?.DeepClone();
        }

        if (fields.Count == 0)
        {
            return null;
        }
        if (channel && fields.Contains("checked_at"))
        {
            payload.Remove("_recheckAfter");
        }
        return new(key, fields.ToArray(), values, payload);
    }

    private static JsonObject NewNetworks(JsonObject input, JsonObject current, JsonObject? previous)
    {
        var additions = new JsonObject();
        foreach (var (name, value) in input)
        {
            var exists = current.TryGetPropertyValue(name, out var actual);
            if (exists && !JsonNode.DeepEquals(actual, value) ||
                previous != null && previous.TryGetPropertyValue(name, out var prior) && !JsonNode.DeepEquals(prior, value))
            {
                throw new InvalidDataException("Directory identity conflict");
            }
            if (!exists && previous?.ContainsKey(name) != true)
            {
                additions[name] = value?.DeepClone();
            }
        }
        return additions;
    }

    private static bool CanVerify(JsonObject input, JsonObject current, JsonObject? previous)
    {
        if (ChannelIdentity.Any(f => !JsonNode.DeepEquals(input[f], current[f])))
        {
            return false;
        }
        return previous == null || !previous.TryGetPropertyValue("_recheckAfter", out var threshold) ||
            input["checked_at"] is { } time && (threshold == null ||
                SeedJson.Time(time.GetValue<string>()) > SeedJson.Time(threshold.GetValue<string>()));
    }

    internal static JsonObject AfterReset(JsonObject previous, JsonObject actual, string? incomingTime, bool publisher)
    {
        var result = previous.DeepClone().AsObject();
        foreach (var field in Approval)
        {
            if (!publisher || field != "limitations")
            {
                result[field] = actual[field]?.DeepClone();
            }
        }
        var latest = new[] { previous["_recheckAfter"]?.GetValue<string>(), previous["checked_at"]?.GetValue<string>(), incomingTime }
            .OfType<string>().Select(t => (DateTime?)SeedJson.Time(t)).Max();
        result["_recheckAfter"] = latest.HasValue ? SeedJson.Format(latest.Value) : null;
        return result;
    }
}
