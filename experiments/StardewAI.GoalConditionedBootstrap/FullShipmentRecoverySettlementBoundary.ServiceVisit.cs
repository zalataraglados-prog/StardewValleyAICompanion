using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;

namespace StardewAI.GoalConditionedBootstrap;

internal static partial class FullShipmentRecoverySettlementBoundaryProjector
{
    // Called only by the three route verifiers. A service at the door can
    // change its access view, never the general save or spending boundary.
    internal static bool MatchesRouteServiceVisit(SnapshotEnvelope before, SnapshotEnvelope after,
        QueueExecutionStepReceipt[]? steps)
    {
        if (before.GameVersion != "1.6.15" || after.GameVersion != before.GameVersion ||
            steps is not { Length: > 0 } || steps[0].SourceStateHash != before.StateHash ||
            steps[^1].AfterStateHash != after.StateHash || steps[0].BeforeGameTick != before.GameTick ||
            steps[^1].AfterGameTick != after.GameTick || after.GameTick <= before.GameTick ||
            steps.Count(s => s.OptionId == "executor.traverse_connector") != 1 ||
            steps.Any(s => s.OptionId is not ("executor.move_to_tile" or "executor.traverse_connector") ||
                s.Status != "applied" || !s.AfterSnapshotFresh || s.PrimitiveVerificationStatus != "verified") ||
            !TryStateValue(before, "player", "location_id", out var from) || from.ValueKind != JsonValueKind.String ||
            !TryStateValue(after, "player", "location_id", out var to) || to.ValueKind != JsonValueKind.String)
            return false;

        if (string.IsNullOrWhiteSpace(from.GetString()) || string.IsNullOrWhiteSpace(to.GetString()) ||
            from.GetString() == to.GetString()) return false;
        var service = Door(from.GetString(), to.GetString());
        if (service is not null) return CompareService(before, after, service);
        service = Door(to.GetString(), from.GetString());
        if (service is not null) return CompareService(after, before, service);
        if (!TryProject(before, out var expected) || !TryProject(after, out var observed)) return false;
        var rows = PersistentStateRows(after).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
        return AlignQuestStands(before, rows) &&
            expected == observed! with { PersistentStateSha256 = HashCanonical(rows) };
    }

    private static string? Door(string? outside, string? inside) => (outside, inside) switch
    {
        ("Town", "ManorHouse") => "multiplayer_wallet",
        ("Town", "JojaMart") => "joja_development",
        ("Mountain" or "SebastianRoom", "ScienceHouse") => "marriage_house",
        ("Town", "ArchaeologyHouse") => "museum",
        ("Town", "CommunityCenter") => "community_center",
        ("IslandWest", "IslandFarmCave") => "island_gourmand",
        _ => null
    };

    private static bool CompareService(SnapshotEnvelope outside, SnapshotEnvelope inside, string field)
    {
        var domain = field == "multiplayer_wallet" ? "player" : "world_progress";
        var flag = field is "museum" or "community_center" ? field + "_is_current_location" : "is_current_location";
        if (!TryStateValue(outside, domain, field, out var remote) || remote.ValueKind != JsonValueKind.Object ||
            !TryStateValue(inside, domain, field, out var local) || local.ValueKind != JsonValueKind.Object ||
            !remote.TryGetProperty(flag, out var away) || away.ValueKind != JsonValueKind.False ||
            !local.TryGetProperty(flag, out var here) || here.ValueKind != JsonValueKind.True ||
            !TryProject(outside, out var expected) || !TryProject(inside, out var observed))
            return false;

        // Rebuild just the outside view from a copy of the inside reading.
        // Hash every other property as read, including future unknown fields.
        var envelope = NormalizePersistentEnvelope(domain, field, inside.State[domain].GetProperty(field));
        var copy = JsonNode.Parse(envelope.GetRawText())!.AsObject();
        if (copy["value"] is not JsonObject view || !ProjectRemoteAccess(field, view)) return false;
        view[flag] = false;
        var rows = PersistentStateRows(inside).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
        rows[domain + "." + field] = JsonSerializer.SerializeToElement(copy);
        AlignQuestStands(outside, rows);
        return expected == observed! with { PersistentStateSha256 = HashCanonical(rows) };
    }

    private static bool ProjectRemoteAccess(string field, JsonObject view)
    {
        switch (field)
        {
            case "multiplayer_wallet":
                if (!StringEquals(view["schema_version"], "multiplayer_wallet.v1") ||
                    !StringEquals(view["projection_status"], "complete_locked_base_1.6.15") ||
                    !StringEquals(view["invocation_policy"], "player_command_only") ||
                    !StringEquals(view["location_id"], "ManorHouse") ||
                    view["ledger_action_tiles"] is not JsonArray { Count: > 0 } tiles ||
                    !tiles.All(t => t is JsonObject tile && StringEquals(tile["action_token"], "LedgerBook") &&
                        StringEquals(tile["action_raw"], "LedgerBook")) ||
                    !StringEquals(view["service_status"], "ready")) return false;
                view["service_status"] = "route_to_manor_house_required";
                return true;
            case "joja_development":
                if (!StringEquals(view["join_action_raw"], "JoinJoja") ||
                    view["projects"] is not JsonArray { Count: > 0 } projects ||
                    view["membership_action_status"] is not JsonValue membership ||
                    !membership.TryGetValue<string>(out _) ||
                    StringEquals(membership, "joja_mart_not_current_location")) return false;
                if (StringEquals(view["membership_action_status"], "ready"))
                {
                    if (!StringEquals(view["host_route_state"], "undecided") ||
                        !CanAfford(view, view["membership_price"])) return false;
                    view["membership_action_status"] = "joja_mart_not_current_location";
                }
                foreach (var row in projects)
                {
                    if (row is not JsonObject project || TextStatus(project) is null or "joja_mart_not_current_location")
                        return false;
                    if (TextStatus(project) != "ready") continue;
                    if (!StringEquals(view["host_route_state"], "joja_locked") ||
                        !CanAfford(view, project["price"])) return false;
                    project["action_status"] = "joja_mart_not_current_location";
                }
                return true;
            case "marriage_house":
                if (!StringEquals(view["carpenter_action_raw"], "Carpenter")) return false;
                if (view["house_upgrade"] is JsonObject upgrade &&
                    TextStatus(upgrade) is "ready" or "robin_not_present_at_counter")
                    upgrade["action_status"] = "science_house_not_current_location";
                if (view["home_renovations"] is JsonObject renovations &&
                    (StringEquals(renovations["service_status"], "ready") ||
                     StringEquals(renovations["service_status"], "robin_not_present_at_service")))
                    renovations["service_status"] = "route_to_carpenter_service_required";
                return true;
            case "museum":
                if (!StringEquals(view["museum_location_id"], "ArchaeologyHouse") ||
                    !StringEquals(view["gunther_action_raw"], "Gunther") ||
                    view["donation_candidates"] is not JsonArray donations) return false;
                foreach (var item in donations.OfType<JsonObject>())
                    if (TextStatus(item) is "ready" or "museum_reward_projection_unavailable" or
                        "museum_reward_action_not_verified" or "museum_no_free_donation_tile")
                        item["action_status"] = "museum_not_current_location";
                return true;
            case "community_center":
                if (view["lifecycle"] is not JsonObject lifecycle ||
                    !StringEquals(lifecycle["schema_version"], "community_center_lifecycle.v1") ||
                    view["bundle_rows"] is not JsonArray bundles) return false;
                foreach (var bundle in bundles.OfType<JsonObject>())
                {
                    if (bundle["reward"] is JsonObject reward &&
                        TextStatus(reward) is "ready" or "community_center_bundle_reward_not_available" or
                            "community_center_bundle_reward_inventory_unavailable" or
                            "community_center_bundle_reward_endpoint_unavailable" or
                            "community_center_missed_rewards_chest_not_visible" or
                            "community_center_bundle_reward_note_unavailable")
                        reward["action_status"] = "community_center_not_current_location";
                    if (bundle["money_payment"] is JsonObject payment)
                        ProjectRemoteNote(payment, vault: true);
                    if (bundle["donation_candidates"] is JsonArray items)
                        foreach (var item in items.OfType<JsonObject>()) ProjectRemoteNote(item, vault: false);
                }
                return true;
            case "island_gourmand":
                return StringEquals(view["schema_version"], "island_gourmand_progress.v1") &&
                       StringEquals(view["location_id"], "IslandFarmCave");
            default: return false;
        }
    }

    private static string? TextStatus(JsonObject item) =>
        item["action_status"] is JsonValue v && v.TryGetValue<string>(out var status) ? status : null;

    private static bool CanAfford(JsonObject view, JsonNode? price) =>
        price is JsonValue cost && cost.TryGetValue<int>(out var required) && required > 0 &&
        view["money"] is JsonValue cash && cash.TryGetValue<int>(out var funds) && funds >= required;

    private static void ProjectRemoteNote(JsonObject item, bool vault)
    {
        var status = TextStatus(item);
        if (status is "ready" or "community_center_junimo_text_not_readable" or
            "community_center_area_note_unavailable" || vault && status == "community_center_vault_payment_unaffordable")
            item["action_status"] = "community_center_not_current_location";
    }
}
