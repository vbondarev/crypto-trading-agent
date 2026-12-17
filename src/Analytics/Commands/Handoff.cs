using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Schema;
using Contract = Json.Schema.JsonSchema;

namespace Analytics.Commands;

public static class Handoff
{
    private static readonly string[] contracts = ["request-context", "evidence-record", "market-evidence",
        "technical-evidence", "coin-profile", "strategy-proposal", "bot-configuration"];
    private static readonly HashSet<string> hard = ["H04_ACTIVE", "DAY_LOSS_LIMIT", "HWM_DRAWDOWN_LIMIT",
        "LEVERAGE_LIMIT", "PORTFOLIO_IM_LIMIT", "BOT_WORST_LOSS_LIMIT", "POSITION_SLOT_LIMIT",
        "GRID_RESERVE_DEFICIT", "LIQUIDATION_DISTANCE_VIOLATION"];
    private static readonly string[] attestations = ["account_evidence_verified", "platform_form_verified",
        "risk_calculations_verified", "required_stress_verified"];
    private static readonly Dictionary<string, Contract> schemas = contracts.ToDictionary(
        name => name == "evidence-record" ? "evidence_records" : name.Replace('-', '_'),
        name => Contract.FromText(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "contracts", name + ".schema.json"))));

    public static JsonObject Validate(JsonObject bundle)
    {
        List<string> errors = [];
        foreach (var (key, schema) in schemas)
        {
            var value = bundle[key];
            if (key == "bot_configuration" && value is null)
            {
                continue;
            }

            if (key == "evidence_records")
            {
                if (value is not JsonArray records)
                {
                    errors.Add(key + ": expected array");
                }
                else
                {
                    for (var i = 0; i < records.Count; i++)
                    {
                        Check(schema, records[i], $"{key}/{i}");
                    }
                }
            }
            else
            {
                Check(schema, value, key);
            }
        }
        var result = errors.Count == 0 ? Inspect(bundle) : new JsonObject();
        result["schema_errors"] = JsonSerializer.SerializeToNode(errors);
        return result;

        void Check(Contract schema, JsonNode? node, string key)
        {
            var evaluation = schema.Evaluate(JsonSerializer.SerializeToElement(node), new EvaluationOptions { OutputFormat = OutputFormat.List });
            if (evaluation.IsValid)
            {
                return;
            }

            var count = errors.Count;
            foreach (var failure in evaluation.Details ?? [])
            {
                if (!failure.IsValid && failure.Errors is { Count: > 0 })
                {
                    errors.Add($"{key}{failure.InstanceLocation}: {string.Join(", ", failure.Errors.Values)}");
                }
            }

            if (count == errors.Count)
            {
                errors.Add(key + ": invalid input");
            }
        }
    }

    private static JsonArray Items(JsonNode? node) => node?.AsArray() ?? [];
    private static bool Any(JsonNode? node) => node is JsonArray { Count: > 0 };
    private static string? Text(JsonNode? node) => node?.GetValue<string>();
    private static bool Missing(JsonNode? node) => string.IsNullOrEmpty(Text(node));

    public static JsonObject Inspect(JsonObject bundle, JsonObject? options = null)
    {
        List<string> issues = [], gaps = [];
        var request = bundle["request_context"];
        var market = bundle["market_evidence"];
        var technical = bundle["technical_evidence"];
        var profile = bundle["coin_profile"];
        var strategy = bundle["strategy_proposal"];
        var bot = bundle["bot_configuration"];
        var records = Items(bundle["evidence_records"]);
        string[] fields = ["symbol", "exchange", "market_type", "settle_coin"];
        if (fields.Take(3).Any(field => Missing(request?["instrument"]?[field])))
        {
            issues.Add("MARKET_IDENTITY_MISSING");
        }

        (string Name, JsonNode? Value)[] sections = [("MARKET", market), ("TECHNICAL", technical), ("COIN", profile), ("BOT", bot)];
        foreach (var (name, value) in sections)
        {
            if (value is JsonObject { Count: > 0 } && fields.Any(k => !JsonNode.DeepEquals(request?["instrument"]?[k], value["instrument"]?[k])))
            {
                issues.Add(name + "_INSTRUMENT_MISMATCH");
            }
        }

        foreach (var (name, value) in sections.Take(3))
        {
            if (!JsonNode.DeepEquals(request?["request_id"], value?["request_id"]))
            {
                issues.Add(name + "_REQUEST_MISMATCH");
            }
        }

        HashSet<string> ids = [];
        foreach (var record in records)
        {
            if (Text(record?["evidence_id"]) is not { Length: > 0 } id || !ids.Add(id))
            {
                issues.Add("DUPLICATE_OR_INVALID_EVIDENCE_ID");
            }
        }

        bool Unknown(JsonNode? id) => !ids.Contains(Text(id) ?? "");
        if (Items(market?["evidence_ids"]).Concat(Items(profile?["evidence_refs"])).Any(Unknown))
        {
            issues.Add("MISSING_EVIDENCE_REFERENCE");
        }

        foreach (var record in records)
        {
            if (Text(record?["access_status"]) is "ACCESS_UNAVAILABLE" or "NOT_CHECKED" && Text(record?["quality"]) == "VERIFIED_SOURCE")
            {
                issues.Add("UNOBSERVED_VERIFIED_EVIDENCE");
            }

            if (Text(record?["source_kind"]) == "COMPUTED" && Items(record?["depends_on"]).Any(Unknown))
            {
                issues.Add("COMPUTED_DEPENDENCY_MISSING");
            }
        }
        if (Items(technical?["indicators"]).Any(i => Text(i?["validation"]) == DecisionText.Verified && (!Any(i?["source_ids"]) || i?["value"] is null)))
        {
            issues.Add("INDICATOR_WITHOUT_DATA");
        }

        var known = Items(options?["known_hard_vetoes"]).Select(v => Text(v) ?? "").Distinct().ToArray();
        var vetoes = known.Where(hard.Contains).ToArray();
        if (vetoes.Length != known.Length)
        {
            issues.Add("UNRECOGNIZED_HARD_VETO_CODE");
        }

        var risk = strategy?["risk_screen"];
        var veto = vetoes.Length > 0 || Text(risk?["model_status"]) == "REJECTED" || Any(risk?["hard_vetoes"]);
        if (Text(market?["coverage"]) != "COMPLETE_FOR_SCOPE")
        {
            gaps.Add("MARKET_COVERAGE_INCOMPLETE");
        }

        if (Any(technical?["gaps"]))
        {
            gaps.Add("TECHNICAL_GAPS");
        }

        if (records.Any(r => Text(r?["access_status"]) != "OBSERVED" || Text(r?["quality"]) is "STALE" or "CONFLICTED" or "UNKNOWN"))
        {
            gaps.Add("UNVERIFIED_OR_UNAVAILABLE_EVIDENCE");
        }

        if (profile is not JsonObject { Count: > 0 } || strategy is not JsonObject { Count: > 0 })
        {
            issues.Add("SYNTHESIS_MISSING");
        }

        var posture = Text(strategy?["posture"]);
        var wait = posture == DecisionText.Wait || Text(strategy?["decision_status"]) is DecisionText.Wait or DecisionText.NeedsData or DecisionText.NotRecommended;
        var recommendation = veto ? DecisionText.NotRecommended : issues.Count != 0 ? DecisionText.NeedsData : wait ? DecisionText.Wait : posture ?? DecisionText.Wait;
        var ready = false;
        if (bot is not null)
        {
            if (veto && Text(bot["readiness"]) != DecisionText.NotRecommended)
            {
                issues.Add("HARD_VETO_WITH_BOT_PROPOSAL");
            }

            if (wait && Any(bot["mapping"]))
            {
                issues.Add("EXECUTABLE_FIELD_MAP_ON_WAIT");
            }

            if (wait && (Any(bot["grid_steps"]) || Any(bot["order_amounts"]) ||
                bot["boundaries"] is JsonObject bounds && bounds.Any(k => k.Value is not null)))
            {
                issues.Add("NUMERIC_GRID_ON_WAIT");
            }

            var platform = Text(request?["preferred_platform"]);
            if (platform == "UNSELECTED")
            {
                issues.Add("PLATFORM_NOT_SELECTED");
            }
            else if (platform != Text(bot["platform"]))
            {
                issues.Add("PLATFORM_MISMATCH");
            }

            if (Text(bot["strategy_ref"]) != Text(strategy?["strategy_id"]))
            {
                issues.Add("STRATEGY_REFERENCE_MISMATCH");
            }

            if (bot["forbidden_automated_execution"]?.GetValue<bool>() != true)
            {
                issues.Add("AUTO_EXECUTION_PROHIBITED");
            }

            ready = Text(bot["readiness"]) == "VERIFIED_FOR_MANUAL_REVIEW";
            if (ready)
            {
                var form = bot["form_evidence"];
                var checks = bot["risk_checks"];
                if (Missing(form?["P01_source"]) || Missing(form?["P02_verified_at"]))
                {
                    issues.Add("P02_NOT_VERIFIED");
                }

                if (Text(checks?["model_status"]) != "PASS" || Any(checks?["missing"]) || Any(checks?["not_evaluable"]))
                {
                    issues.Add("RISK_UNVERIFIED");
                }

                if (!Any(bot["mapping"]) || Items(bot["mapping"]).Any(f => Text(f?["verified_status"]) != DecisionText.Verified || Missing(f?["source_ref"])))
                {
                    issues.Add("UI_FIELDS_UNVERIFIED");
                }

                if (attestations.Any(k => options?[k]?.GetValue<bool>() != true))
                {
                    issues.Add("FINAL_VERIFICATION_NOT_ATTESTED");
                }

                if (ids.Count == 0 || !Any(market?["evidence_ids"]) || !Items(technical?["candles_by_timeframe"])
                    .Any(c => Text(c?["candle_completeness"]) == DecisionText.Verified && c?["count_closed"]?.GetValue<double>() > 0))
                {
                    issues.Add("REAL_MARKET_EVIDENCE_INSUFFICIENT");
                }

                if (bundle["synthetic"]?.GetValue<bool>() == true)
                {
                    issues.Add("SYNTHETIC_READY_PROHIBITED");
                }

                if (veto || wait || issues.Count > 0 || gaps.Count > 0)
                {
                    issues.Add("UNSUPPORTED_READY");
                }
            }
        }
        return JsonSerializer.SerializeToNode(new
        {
            issues = issues.Distinct(), gaps, known_hard_vetoes = vetoes, recommendation,
            can_publish_verified_manual_config = ready && issues.Count == 0 && gaps.Count == 0 && !veto && !wait,
            execution_authorized = false,
        })!.AsObject();
    }
}
