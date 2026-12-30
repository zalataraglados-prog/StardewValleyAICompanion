using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Training;
using StardewAI.Core.Infrastructure;

namespace StardewAI.Core.Training;

// The rank-time counterfactual and the live queue must use identical objective
// identities. This matcher only reads the caller's current-day decisions.
public static class DailyObjectiveFilter
{
    public const string DoorGreeting = "greeting_behind_friendship_door";
    public const string UnreachableFarmTarget = "unreachable_farm_target";
    public const string RejectedGrab = "unchanged_full_bag_grab";

    public static IReadOnlyList<string> MasterAnglerContinuationNames { get; } = Array.AsReadOnly(new string[]
    {
        "master_angler_target_qualified_item_id",
        "master_angler_target_location",
        "master_angler_source_kind",
        "master_angler_source_key",
        "master_angler_window_first_total_day",
        "master_angler_window_last_total_day",
        "master_angler_target_total_day",
        "master_angler_effective_start_time",
        "master_angler_last_cast_time_exclusive",
        "master_angler_stage_one_deadline_total_day_exclusive",
        "master_angler_window_index_path",
        "master_angler_window_index_sha256",
        "master_angler_validation_status",
        "master_angler_runtime_terminal_validation_required",
        MasterAnglerRouteTimingValidator.CalibrationPathParameter,
        MasterAnglerRouteTimingValidator.CalibrationSha256Parameter,
        MasterAnglerRouteTimingValidator.ValidationRequiredParameter
    });

    public static bool ValidSuppression(JsonObject? row) =>
        row is not null && (row["verified_purchase"] is null ||
            row["verified_purchase"] is JsonObject cost &&
            cost["paid"] is JsonValue paid && paid.TryGetValue<long>(out var amount) && amount is > 0 and <= int.MaxValue &&
            cost["gained"] is JsonValue gained && gained.TryGetValue<long>(out var count) && count is > 0 and <= int.MaxValue);

    // Compare the same unbound pool the live compiler would receive. Removing
    // a daily suppression must not renumber a candidate into a rank-one gate.
    internal static PolicyEventCandidatePrediction[] RetainForComparison(
        PolicyEventCandidatePrediction[] ordinary, IReadOnlyCollection<JsonObject>? day)
    {
        if (day is not { Count: > 0 }) return ordinary;
        return ordinary.Where(candidate =>
        {
            var row = JsonSerializer.SerializeToNode(candidate)!.AsObject();
            return !day.Any(stop => MatchesSuppression(row, stop)) && TradeExclusion(row, false, day) is null;
        }).ToArray();
    }

    public static string? TradeExclusion(JsonObject row, bool primary, IReadOnlyCollection<JsonObject> day)
    {
        var option = ReadString(row, "option_id");
        if (option == "economy.buy_supplies" && !primary)
            return "unbound_purchase_has_no_planned_use";
        if (option is "economy.sell_items" or "economy.ship_items" &&
            int.TryParse(row["unit_price"]?.ToString(), out var price) && price >= 0 &&
            day.Any(order => order["verified_purchase"] is JsonObject cost &&
                ReadString(order, "qualified_item_id") == ReadString(row, "qualified_item_id") &&
                price * cost["gained"]!.GetValue<long>() < cost["paid"]!.GetValue<long>()))
            return "same_day_resale_below_verified_unit_cost";
        return null;
    }

    public static string? GreetingTarget(JsonObject row) =>
        row["parameters"] is JsonArray parameters
            ? DailyGreeting.Target(ReadString(row, "option_id"), ReadString(row, "kind"), ReadString(row, "candidate_id"),
                parameters.OfType<JsonObject>().Select(p => (ReadString(p, "name"), ReadString(p, "value"))))
            : null;

    public static bool MatchesSuppression(JsonObject row, JsonObject stop)
    {
        if (ReadString(stop, "kind") == DoorGreeting)
            return ReadString(row, "kind") == "route_connector_tile" &&
                GreetingTarget(row) == ReadString(stop, "npc_name") &&
                ReadCandidateParameter(row, "target_location") == ReadString(stop, "target_location");
        if (MatchesContinuation(row, stop)) return true;
        // Only a failed, bound walk is shared across the two owners, never
        // an ordinary release, a completed objective or a paused wait.
        return stop["failed_greeting"] is JsonValue flag && flag.TryGetValue<bool>(out var failed) && failed &&
            ReadString(stop, "failed_contact_map") is { Length: > 0 } map && map == ReadString(stop, "target_location") &&
            (ReadString(stop, "option_id"), ReadString(row, "option_id")) is
                ("social.talk_npc", "quest.advance") or ("quest.advance", "social.talk_npc") &&
            GreetingTarget(row) == ReadString(stop, "npc_name");
    }

    public static bool IsBoardTrip(JsonObject? objective) =>
        ReadString(objective, "kind") == "quest" && ReadString(objective, "option_id") == "quest.accept_daily" &&
        ReadString(objective, "quest_offer_fingerprint") is { Length: 64 } id &&
        ReadString(objective, "quest_candidate_id") == "daily_quest_offer:" + id;

    public static bool MatchesContinuation(JsonObject candidate, JsonObject continuation)
    {
        var optionId = ReadString(candidate, "option_id");
        if (!string.Equals(optionId, ReadString(continuation, "option_id"), StringComparison.Ordinal))
        {
            return false;
        }

        if (ReadString(continuation, "kind") == UnreachableFarmTarget)
            return ReadString(candidate, "candidate_id") == ReadString(continuation, "candidate_id");
        if (ReadString(continuation, "kind") == RejectedGrab)
            return ReadString(candidate, "kind") == "harvest_crop_tile" &&
                ReadString(candidate, "candidate_id") == ReadString(continuation, "candidate_id") &&
                ReadString(candidate, "qualified_item_id") == ReadString(continuation, "item") &&
                ReadCandidateParameter(candidate, "harvest_source_seed_id") == ReadString(continuation, "seed");

        if (string.Equals(
                ReadString(continuation, "kind"),
                "master_angler",
                StringComparison.Ordinal))
        {
            var kind = ReadString(candidate, "kind");
            var expectedOption = ReadString(continuation, "option_id");
            var allowedKind = string.Equals(
                    expectedOption,
                    "fishing.collect_crab_pots",
                    StringComparison.Ordinal)
                ? kind == "collect_crab_pot"
                : kind is "route_connector_tile" or
                    "clear_obstacle_tile" or
                    "catch_fish";
            return allowedKind &&
                MasterAnglerStableIdentityMatches(candidate, continuation);
        }

        if (string.Equals(ReadString(continuation, "kind"), "mail", StringComparison.Ordinal))
        {
            if (string.Equals(
                    ReadString(candidate, "kind"),
                    "process_open_letter",
                    StringComparison.Ordinal))
            {
                var expectedMenuIdentity = ReadString(
                    continuation,
                    "mail_menu_identity_sha256");
                return string.IsNullOrWhiteSpace(expectedMenuIdentity) ||
                    CandidateParameterMatchesContinuation(
                        candidate,
                        continuation,
                        "mail_menu_identity_sha256");
            }

            var expectedMailId = ReadString(continuation, "mail_id");
            if (string.IsNullOrWhiteSpace(expectedMailId))
            {
                return false;
            }
            var candidateMailId = ReadCandidateParameter(
                candidate,
                "continuation.mail_id");
            if (string.IsNullOrWhiteSpace(candidateMailId))
            {
                candidateMailId = ReadCandidateParameter(
                    candidate,
                    "target_runtime_identity");
            }
            return string.Equals(
                candidateMailId,
                expectedMailId,
                StringComparison.Ordinal);
        }

        if (string.Equals(ReadString(continuation, "kind"), "home_renovation", StringComparison.Ordinal))
        {
            return CandidateParameterMatchesContinuation(candidate, continuation, "renovation_id") &&
                CandidateParameterMatchesContinuation(candidate, continuation, "selected_index") &&
                CandidateParameterMatchesContinuation(candidate, continuation, "renovation_reason") &&
                CandidateParameterMatchesContinuation(candidate, continuation, "confirm_renovation") &&
                CandidateParameterMatchesContinuation(candidate, continuation, "confirm_destructive");
        }
        if (string.Equals(ReadString(continuation, "kind"), "movie_theater", StringComparison.Ordinal))
        {
            return CandidateParameterMatchesContinuation(candidate, continuation, "movie_id") &&
                CandidateParameterMatchesContinuation(candidate, continuation, "movie_guest_name") &&
                CandidateParameterMatchesContinuation(candidate, continuation, "movie_concession_id") &&
                CandidateParameterMatchesContinuation(candidate, continuation, "movie_objective_key");
        }
        if (string.Equals(ReadString(continuation, "kind"), "prize_ticket_reward", StringComparison.Ordinal))
        {
            return CandidateParameterMatchesContinuation(candidate, continuation, "expected_prize_level") &&
                CandidateParameterMatchesContinuation(candidate, continuation, "expected_reward_fingerprint");
        }
        if (string.Equals(ReadString(continuation, "kind"), "multiplayer_wallet", StringComparison.Ordinal))
        {
            return CandidateParameterMatchesContinuation(candidate, continuation, "wallet_operation") &&
                CandidateParameterMatchesContinuation(candidate, continuation, "wallet_reason") &&
                CandidateParameterMatchesContinuation(candidate, continuation, "confirm_wallet_operation") &&
                CandidateParameterMatchesContinuation(candidate, continuation, "confirm_wallet_transfer") &&
                CandidateParameterMatchesContinuation(candidate, continuation, "wallet_recipient_player_id") &&
                CandidateParameterMatchesContinuation(candidate, continuation, "wallet_transfer_amount");
        }
        if (string.Equals(ReadString(continuation, "kind"), "bobber_selection", StringComparison.Ordinal))
        {
            return CandidateParameterMatchesContinuation(candidate, continuation, "bobber_style_id") &&
                CandidateParameterMatchesContinuation(candidate, continuation, "bobber_reason") &&
                CandidateParameterMatchesContinuation(candidate, continuation, "confirm_bobber_style");
        }
        if (string.Equals(ReadString(continuation, "kind"), "jukebox_selection", StringComparison.Ordinal))
        {
            return CandidateParameterMatchesContinuation(candidate, continuation, "jukebox_track_id") &&
                CandidateParameterMatchesContinuation(candidate, continuation, "jukebox_reason") &&
                CandidateParameterMatchesContinuation(candidate, continuation, "confirm_jukebox_track");
        }
        if (string.Equals(ReadString(continuation, "kind"), "geode_processing", StringComparison.Ordinal))
        {
            return CandidateParameterMatchesContinuation(candidate, continuation, "geode_qualified_item_id") &&
                CandidateParameterMatchesContinuation(candidate, continuation, "geode_purpose");
        }

        if (string.Equals(ReadString(continuation, "kind"), "field_office_donation", StringComparison.Ordinal))
        {
            return CandidateParameterMatchesContinuation(candidate, continuation, "inventory_slot_index") &&
                CandidateParameterMatchesContinuation(candidate, continuation, "qualified_item_id") &&
                CandidateParameterMatchesContinuation(candidate, continuation, "target_piece_index") &&
                CandidateParameterMatchesContinuation(candidate, continuation, "confirm_donation");
        }

        if (string.Equals(ReadString(continuation, "kind"), "museum_donation", StringComparison.Ordinal))
        {
            return CandidateParameterMatchesContinuation(candidate, continuation, "inventory_slot_index") &&
                CandidateParameterMatchesContinuation(candidate, continuation, "qualified_item_id");
        }

        if (string.Equals(ReadString(continuation, "kind"), "community_center_donation", StringComparison.Ordinal))
        {
            return CandidateParameterMatchesContinuation(candidate, continuation, "bundle_data_key") &&
                CandidateParameterMatchesContinuation(candidate, continuation, "bundle_ingredient_index") &&
                CandidateParameterMatchesContinuation(candidate, continuation, "inventory_slot_index") &&
                CandidateParameterMatchesContinuation(candidate, continuation, "qualified_item_id") &&
                CandidateParameterMatchesContinuation(candidate, continuation, "expected_item_quality") &&
                CandidateParameterMatchesContinuation(candidate, continuation, "required_stack");
        }

        if (string.Equals(ReadString(continuation, "kind"), "community_center_reward", StringComparison.Ordinal))
        {
            return CandidateParameterMatchesContinuation(candidate, continuation, "bundle_data_key") &&
                CandidateParameterMatchesContinuation(candidate, continuation, "bundle_id") &&
                CandidateParameterMatchesContinuation(candidate, continuation, "qualified_item_id") &&
                CandidateParameterMatchesContinuation(candidate, continuation, "reward_claim_mode");
        }

        if (string.Equals(ReadString(continuation, "kind"), "community_center_money_payment", StringComparison.Ordinal))
        {
            if (!CandidateParameterMatchesContinuation(candidate, continuation, "bundle_data_key") ||
                !CandidateParameterMatchesContinuation(candidate, continuation, "bundle_id"))
            {
                return false;
            }

            if (!string.Equals(ReadString(candidate, "kind"), "route_connector_tile", StringComparison.Ordinal))
            {
                return CandidateParameterMatchesContinuation(candidate, continuation, "price");
            }

            return ReadCandidateParameter(candidate, "continuation.route_kind") == "native_money_payment" &&
                ReadCandidateParameter(candidate, "continuation.source_id") == "money" &&
                ReadCandidateParameter(candidate, "continuation.required_money") ==
                    ReadString(continuation, "price");
        }

        if (string.Equals(ReadString(continuation, "kind"), "field_office_survey", StringComparison.Ordinal))
        {
            return CandidateParameterMatchesContinuation(candidate, continuation, "survey_kind") &&
                CandidateParameterMatchesContinuation(candidate, continuation, "survey_answer");
        }
        if (string.Equals(ReadString(continuation, "kind"), "island_gourmand", StringComparison.Ordinal))
        {
            return CandidateParameterMatchesContinuation(candidate, continuation, "request_index_before") &&
                CandidateParameterMatchesContinuation(candidate, continuation, "required_crop_item_id") &&
                CandidateParameterMatchesContinuation(candidate, continuation, "gourmand_interaction_stage");
        }
        if (string.Equals(ReadString(continuation, "kind"), "calico_jack", StringComparison.Ordinal))
        {
            return CandidateParameterMatchesContinuation(candidate, continuation, "calico_target_club_coins") &&
                CandidateParameterMatchesContinuation(candidate, continuation, "calico_target_item_id");
        }
        if (string.Equals(ReadString(continuation, "kind"), "slots", StringComparison.Ordinal))
        {
            return CandidateParameterMatchesContinuation(candidate, continuation, "slots_target_club_coins") &&
                CandidateParameterMatchesContinuation(candidate, continuation, "slots_target_item_id");
        }
        if (string.Equals(ReadString(continuation, "kind"), "crane_game", StringComparison.Ordinal))
        {
            return CandidateParameterMatchesContinuation(candidate, continuation, "crane_selection_policy") &&
                CandidateParameterMatchesContinuation(candidate, continuation, "crane_fee_gold");
        }
        if (string.Equals(ReadString(continuation, "kind"), "prairie_king", StringComparison.Ordinal))
        {
            return CandidateParameterMatchesContinuation(
                candidate,
                continuation,
                "prairie_king_completion_goal");
        }

        if (string.Equals(
                ReadString(continuation, "kind"),
                "economy_purchase",
                StringComparison.Ordinal))
        {
            var candidateShopId = ReadString(candidate, "shop_id");
            if (optionId == CrabPotSupplyIdentity.OptionId &&
                (!CrabPotSupplyIdentity.Matches(
                    optionId, candidateShopId, ReadString(candidate, "qualified_item_id"),
                    ReadCandidateParameter(candidate, CrabPotSupplyIdentity.KindParameter)) ||
                 !CandidateParameterMatchesContinuation(candidate, continuation, "crab_pot_supply_kind") ||
                 !CandidateParameterMatchesContinuation(candidate, continuation, "quantity")))
                return false;
            if (string.IsNullOrWhiteSpace(candidateShopId))
            {
                candidateShopId = ReadCandidateParameter(
                    candidate,
                    "continuation.shop_id");
            }
            var candidateQualifiedItemId = ReadString(
                candidate,
                "qualified_item_id");
            if (string.IsNullOrWhiteSpace(candidateQualifiedItemId))
            {
                candidateQualifiedItemId = ReadCandidateParameter(
                    candidate,
                    "continuation.qualified_item_id");
            }
            return string.Equals(
                    candidateShopId,
                    ReadString(continuation, "shop_id"),
                    StringComparison.OrdinalIgnoreCase) &&
                string.Equals(
                    candidateQualifiedItemId,
                    ReadString(continuation, "qualified_item_id"),
                    StringComparison.Ordinal) &&
                CandidateParameterMatchesContinuation(
                    candidate,
                    continuation,
                    "stock_id") &&
                CandidateParameterMatchesContinuation(
                    candidate,
                    continuation,
                    "output_stack_per_purchase") &&
                CandidateParameterMatchesContinuation(
                    candidate,
                    continuation,
                    "output_quality") &&
                (string.IsNullOrWhiteSpace(ReadString(
                        continuation,
                        "stock_id")) ||
                    CandidateParameterMatchesContinuation(
                        candidate,
                        continuation,
                        "max_unit_price"));
        }
        if (string.Equals(
                ReadString(continuation, "kind"),
                "economy_sale",
                StringComparison.Ordinal))
        {
            var candidateShopId = ReadString(candidate, "shop_id");
            if (string.IsNullOrWhiteSpace(candidateShopId))
            {
                candidateShopId = ReadCandidateParameter(
                    candidate,
                    "continuation.shop_id");
            }
            var candidateQualifiedItemId = ReadString(
                candidate,
                "qualified_item_id");
            if (string.IsNullOrWhiteSpace(candidateQualifiedItemId))
            {
                candidateQualifiedItemId = ReadCandidateParameter(
                    candidate,
                    "continuation.qualified_item_id");
            }
            // Broad menu rows expose the numeric slot directly, without a
            // route continuation. A carried slot must agree if both exist.
            var candidateSlotIndex = candidate["slot_index"]?.ToString();
            var carriedSlot = ReadCandidateParameter(candidate, "continuation.slot_index");
            if (string.IsNullOrWhiteSpace(candidateSlotIndex)) candidateSlotIndex = carriedSlot;
            else if (carriedSlot.Length > 0 && candidateSlotIndex != carriedSlot) return false;
            return string.Equals(
                    candidateShopId,
                    ReadString(continuation, "shop_id"),
                    StringComparison.OrdinalIgnoreCase) &&
                string.Equals(
                    candidateQualifiedItemId,
                    ReadString(continuation, "qualified_item_id"),
                    StringComparison.Ordinal) &&
                string.Equals(
                    candidateSlotIndex,
                    ReadString(continuation, "slot_index"),
                    StringComparison.Ordinal);
        }
        if (string.Equals(
                ReadString(continuation, "kind"),
                "economy_shipping",
                StringComparison.Ordinal))
        {
            return OptionalIdentityMatches(
                    candidate,
                    continuation,
                    "qualified_item_id",
                    "continuation.qualified_item_id") &&
                OptionalIdentityMatches(
                    candidate,
                    continuation,
                    "slot_index",
                    "continuation.slot_index") &&
                CandidateParameterMatchesContinuation(
                    candidate,
                    continuation,
                    "quantity") &&
                CandidateParameterMatchesContinuation(
                    candidate,
                    continuation,
                    "expected_unit_price") &&
                CandidateParameterMatchesContinuation(
                    candidate,
                    continuation,
                    "bin_location") &&
                CandidateParameterMatchesContinuation(
                    candidate,
                    continuation,
                    "bin_tile_x") &&
                CandidateParameterMatchesContinuation(
                    candidate,
                    continuation,
                    "bin_tile_y");
        }

        if (string.Equals(ReadString(continuation, "kind"), "machine", StringComparison.Ordinal))
        {
            return MatchesMachineContinuation(candidate, continuation);
        }
        if (string.Equals(
                ReadString(continuation, "kind"),
                "machine_placement",
                StringComparison.Ordinal))
        {
            return MatchesMachinePlacementContinuation(
                candidate,
                continuation);
        }
        if (string.Equals(ReadString(continuation, "kind"), "quest", StringComparison.Ordinal))
        {
            if (IsBoardTrip(continuation))
                return ReadString(candidate, "kind") is "route_connector_tile" or "daily_quest_board_approach" or "accept_daily_quest" &&
                    ReadCandidateParameter(candidate, "quest_interaction_kind") == "accept_daily" &&
                    ReadCandidateParameter(candidate, "quest_candidate_id") == ReadString(continuation, "quest_candidate_id") &&
                    ReadCandidateParameter(candidate, "quest_offer_fingerprint") == ReadString(continuation, "quest_offer_fingerprint");
            return string.Equals(
                ReadCandidateParameter(candidate, "quest_candidate_id"),
                ReadString(continuation, "quest_candidate_id"),
                StringComparison.Ordinal) &&
                (ReadCandidateParameter(candidate, "quest_runtime_type") != "SocializeQuest" ||
                    OptionalIdentityMatches(candidate, continuation, "npc_name", "continuation.npc_name"));
        }

        var npcName = ReadCandidateParameter(candidate, "continuation.npc_name");
        if (string.IsNullOrWhiteSpace(npcName))
        {
            npcName = ReadCandidateParameter(candidate, "npc_name");
        }
        if (!string.Equals(npcName, ReadString(continuation, "npc_name"), StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return OptionalIdentityMatches(candidate, continuation, "slot_index", "continuation.slot_index") &&
            OptionalIdentityMatches(candidate, continuation, "qualified_item_id", "continuation.qualified_item_id") &&
            OptionalIdentityMatches(candidate, continuation, "partnership_action_kind", "continuation.partnership_action_kind");
    }

    private static bool MatchesMachineContinuation(JsonObject candidate, JsonObject continuation)
    {
        var expectedExecutionOption = ReadString(continuation, "execution_option_id");
        var candidateExecutionOption = ReadCandidateParameter(candidate, "continuation.option_id");
        var expectedLocation = ReadString(continuation, "machine_location_id");
        var candidateLocation = ReadCandidateParameter(candidate, "continuation.machine_location_id");
        var expectedX = ReadString(continuation, "machine_tile_x");
        var expectedY = ReadString(continuation, "machine_tile_y");
        var candidateX = ReadCandidateParameter(candidate, "continuation.machine_tile_x");
        var candidateY = ReadCandidateParameter(candidate, "continuation.machine_tile_y");

        if (string.IsNullOrWhiteSpace(candidateExecutionOption))
        {
            var kind = ReadString(candidate, "kind");
            candidateExecutionOption = string.Equals(kind, "collect_machine_output_tile", StringComparison.Ordinal)
                ? "executor.collect_machine_output"
                : string.Equals(kind, "load_machine_input_tile", StringComparison.Ordinal)
                    ? "executor.load_machine_input"
                    : string.Equals(kind, "craft_machine_item", StringComparison.Ordinal)
                        ? "executor.craft_machine_item"
                    : string.Equals(kind, "craft_storage_item", StringComparison.Ordinal)
                        ? "executor.craft_storage_item"
                    : string.Equals(kind, "craft_crab_pot", StringComparison.Ordinal)
                        ? "executor.craft_crab_pot"
                    : string.Equals(kind, "craft_rain_totem", StringComparison.Ordinal)
                        ? "executor.craft_rain_totem"
                    : string.Empty;
            candidateLocation = ReadString(candidate, "location_id");
            candidateX = candidate["tile_x"]?.ToString() ?? string.Empty;
            candidateY = candidate["tile_y"]?.ToString() ?? string.Empty;
        }

        return string.Equals(candidateExecutionOption, expectedExecutionOption, StringComparison.Ordinal) &&
            string.Equals(candidateLocation, expectedLocation, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(candidateX, expectedX, StringComparison.Ordinal) &&
            string.Equals(candidateY, expectedY, StringComparison.Ordinal);
    }

    private static bool MatchesMachinePlacementContinuation(
        JsonObject candidate,
        JsonObject continuation)
    {
        var kind = ReadString(candidate, "kind");
        var location = ReadString(candidate, "location_id");
        var slot = candidate["slot_index"]?.ToString() ??
            string.Empty;
        var qualifiedItemId = ReadString(
            candidate,
            "qualified_item_id");
        var relocationIntentId = ReadCandidateParameter(
            candidate,
            "relocation_intent_id");
        if (string.Equals(
                kind,
                "route_connector_tile",
                StringComparison.Ordinal))
        {
            location = ReadCandidateParameter(
                candidate,
                "continuation.machine_location_id");
            slot = ReadCandidateParameter(
                candidate,
                "continuation.machine_inventory_slot_index");
            qualifiedItemId = ReadCandidateParameter(
                candidate,
                "continuation.machine_qualified_item_id");
            relocationIntentId = ReadCandidateParameter(
                candidate,
                "continuation.relocation_intent_id");
        }
        else if (!string.Equals(
                     kind,
                     "place_machine_item",
                     StringComparison.Ordinal))
        {
            return false;
        }

        return string.Equals(
                location,
                ReadString(
                    continuation,
                    "machine_location_id"),
                StringComparison.OrdinalIgnoreCase) &&
            string.Equals(
                slot,
                ReadString(
                    continuation,
                    "machine_inventory_slot_index"),
                StringComparison.Ordinal) &&
            string.Equals(
                qualifiedItemId,
                ReadString(
                    continuation,
                    "machine_qualified_item_id"),
                StringComparison.Ordinal) &&
            OptionalValueMatches(
                relocationIntentId,
                ReadString(
                    continuation,
                    "relocation_intent_id"));
    }

    private static bool OptionalValueMatches(
        string actual,
        string expected)
    {
        return string.IsNullOrWhiteSpace(expected) ||
            string.Equals(
                actual,
                expected,
                StringComparison.Ordinal);
    }

    private static bool OptionalIdentityMatches(JsonObject candidate, JsonObject continuation, string directName, string continuationName)
    {
        var expected = ReadString(continuation, directName);
        if (string.IsNullOrWhiteSpace(expected))
        {
            return true;
        }

        var actual = ReadCandidateParameter(candidate, continuationName);
        if (string.IsNullOrWhiteSpace(actual))
        {
            actual = ReadCandidateParameter(candidate, directName);
        }
        if (string.IsNullOrWhiteSpace(actual) && candidate.TryGetPropertyValue(directName, out var directValue))
        {
            actual = directValue?.ToString() ?? string.Empty;
        }
        return string.Equals(actual, expected, StringComparison.Ordinal);
    }

    private static bool CandidateParameterMatchesContinuation(
        JsonObject candidate,
        JsonObject continuation,
        string name)
    {
        var expected = ReadString(continuation, name);
        if (string.IsNullOrWhiteSpace(expected))
        {
            return true;
        }

        var actual = ReadCandidateParameter(candidate, "continuation." + name);
        if (string.IsNullOrWhiteSpace(actual))
        {
            actual = ReadCandidateParameter(candidate, name);
        }
        if (string.IsNullOrWhiteSpace(actual) &&
            candidate.TryGetPropertyValue(name, out var directValue))
        {
            actual = directValue?.ToString() ?? string.Empty;
        }
        return string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);
    }

    private static bool MasterAnglerStableIdentityMatches(
        JsonObject candidate,
        JsonObject continuation)
    {
        return MasterAnglerContinuationNames
            .Where(name => !string.Equals(
                name,
                "master_angler_effective_start_time",
                StringComparison.Ordinal))
            .All(name => CandidateParameterMatchesContinuation(
                candidate,
                continuation,
                name));
    }

    private static string ReadString(JsonObject? obj, string propertyName)
    {
        return obj is not null && obj.TryGetPropertyValue(propertyName, out var value) && value is JsonValue jsonValue && jsonValue.TryGetValue<string>(out var result)
            ? result
            : string.Empty;
    }

    private static string ReadCandidateParameter(JsonObject candidate, string name)
    {
        var parameters = candidate["parameters"]?.AsArray();
        if (parameters is null)
        {
            return string.Empty;
        }

        var parameter = parameters
            .Select(node => node?.AsObject())
            .FirstOrDefault(value => value is not null && string.Equals(ReadString(value, "name"), name, StringComparison.Ordinal));
        return ReadString(parameter, "value");
    }
}
