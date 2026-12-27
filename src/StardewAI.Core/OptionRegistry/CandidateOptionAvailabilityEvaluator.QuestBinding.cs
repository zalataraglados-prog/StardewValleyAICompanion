using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.Strategy;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.OptionRegistry
{
    public sealed partial class CandidateOptionAvailabilityEvaluator
    {
        private EventCandidate[] BindQuestCandidates(
            SnapshotEnvelope snapshot,
            QuestProgressRef[] quests,
            SpecialOrderProgressRef[] orders,
            QuestCandidateRef[] ordinaryCandidates,
            QuestCandidateRef[] specialOrderCandidates,
            StrategyCommitmentLedger? commitmentLedger)
        {
            var results = new List<EventCandidate>();
            foreach (var candidate in ordinaryCandidates)
            {
                var quest = quests.FirstOrDefault(row =>
                    string.Equals(row.Id, candidate.QuestId, StringComparison.Ordinal) &&
                    string.Equals(row.RuntimeType, candidate.RuntimeType, StringComparison.Ordinal));
                results.AddRange(BindOrdinaryQuestCandidate(
                    snapshot,
                    candidate,
                    quest,
                    commitmentLedger));
            }

            foreach (var candidate in specialOrderCandidates)
            {
                var order = orders.FirstOrDefault(row =>
                    string.Equals(row.QuestKey, candidate.QuestKey, StringComparison.Ordinal));
                results.AddRange(BindSpecialOrderCandidate(
                    snapshot,
                    candidate,
                    order,
                    commitmentLedger));
            }

            return results.ToArray();
        }

        private IEnumerable<EventCandidate> BindOrdinaryQuestCandidate(
            SnapshotEnvelope snapshot,
            QuestCandidateRef candidate,
            QuestProgressRef? quest,
            StrategyCommitmentLedger? commitmentLedger)
        {
            if (quest is null)
            {
                return new[] { BlockedQuestCandidate(snapshot, candidate, "quest_live_row_not_found") };
            }

            switch (candidate.NextActionCategory)
            {
                case "craft_item":
                    return BindCraftingQuestCandidates(
                        snapshot,
                        candidate,
                        commitmentLedger);
                case "construct_building":
                    return BindBuildingQuestCandidates(snapshot, candidate, commitmentLedger);
                case "fish_for_item":
                    return BindExactFishingCandidate(snapshot, candidate);
                case "slay_monsters":
                    return BindOrdinarySlayCandidates(snapshot, candidate, quest, commitmentLedger);
                case "harvest_items":
                    return BindOrdinaryItemHarvestCandidates(snapshot, candidate);
                case "collect_resources":
                    return BindOrdinaryResourceCollectionCandidates(
                        snapshot,
                        candidate,
                        commitmentLedger);
                case "go_to_location":
                    return new[] { BindQuestLocationRoute(snapshot, candidate, candidate.RequiredTargetLocation) };
                case "trigger_location_event":
                    return new[]
                    {
                        BindBasicQuestLocationEventRoute(snapshot, candidate)
                    };
                case "deliver_to_npc":
                    return new[] { BindQuestNpcCandidate(snapshot, candidate, candidate.RequiredTargetNpc, "offer_item",
                        candidate.RequiredItemId, null, candidate.RequiredTargetCount, commitmentLedger) };
                case "return_to_npc":
                    return new[] { BindQuestNpcCandidate(snapshot, candidate, candidate.RequiredTargetNpc, "report", string.Empty, null) };
                case "return_lost_item_to_npc":
                case "return_secret_lost_item_to_npc":
                    if (!FindQuestInventoryItem(snapshot, candidate.RequiredItemId, null, 1).HasValue)
                    {
                        return new[] { BlockedQuestCandidate(snapshot, candidate, "quest_lost_item_not_in_inventory") };
                    }
                    return new[] { BindQuestNpcCandidate(snapshot, candidate, candidate.RequiredTargetNpc, "report", string.Empty, null) };
                case "find_lost_item":
                    return new[] { BindLostItemCandidate(snapshot, candidate) };
                case "greet_npcs":
                    // The remaining people are alternatives, not an ordered itinerary.
                    var names = new HashSet<string>(quest.PerTypeFields.WhoToGreet, StringComparer.Ordinal);
                    var greetings = SocialCandidates(snapshot, "social.talk_npc", Array.Empty<string>(),
                            Array.Empty<SmallModelActionParameter>())
                        .Where(row => names.Contains(ReadParameter(row.Parameters, "npc_name")))
                        .Select(row => BindQuestNpcCandidate(snapshot, candidate,
                            ReadParameter(row.Parameters, "npc_name"), "report", string.Empty, null, contact: row))
                        .ToArray();
                    return greetings.Length > 0 ? greetings : new[]
                    {
                        BlockedQuestCandidate(snapshot, candidate, "quest_target_npc_not_in_transparent_social_projection")
                    };
                default:
                    return new[] { BlockedQuestCandidate(snapshot, candidate, "quest_objective_binding_not_executable:" + candidate.NextActionCategory) };
            }
        }

        private EventCandidate BindLostItemCandidate(
            SnapshotEnvelope snapshot,
            QuestCandidateRef quest)
        {
            if (string.IsNullOrWhiteSpace(quest.RequiredTargetLocation) ||
                !quest.RequiredTargetTileX.HasValue ||
                !quest.RequiredTargetTileY.HasValue ||
                string.IsNullOrWhiteSpace(quest.RequiredItemId))
            {
                return BlockedQuestCandidate(snapshot, quest, "lost_item_exact_target_fields_missing");
            }

            var currentLocation = ReadStateFieldString(snapshot, "player", "location_id");
            if (!string.Equals(currentLocation, quest.RequiredTargetLocation, StringComparison.OrdinalIgnoreCase))
            {
                return BindQuestLocationRoute(snapshot, quest, quest.RequiredTargetLocation);
            }

            var targetX = quest.RequiredTargetTileX.Value;
            var targetY = quest.RequiredTargetTileY.Value;
            var pickup = SpawnedObjectForagingCandidates(snapshot)
                .FirstOrDefault(candidate =>
                    candidate.TileX == targetX &&
                    candidate.TileY == targetY &&
                    ItemIdentityMatches(candidate.ItemId, candidate.QualifiedItemId, quest.RequiredItemId));
            if (pickup is null)
            {
                return BlockedQuestCandidate(
                    snapshot,
                    quest,
                    "lost_item_spawned_object_not_present_at_exact_target:" +
                    quest.RequiredTargetLocation + ":" + targetX + "," + targetY);
            }

            return AttachQuest(
                pickup,
                quest,
                new[]
                {
                    Parameter("quest_lost_item_target_tile_x", targetX.ToString(CultureInfo.InvariantCulture)),
                    Parameter("quest_lost_item_target_tile_y", targetY.ToString(CultureInfo.InvariantCulture))
                });
        }

        private IEnumerable<EventCandidate> BindSpecialOrderCandidate(
            SnapshotEnvelope snapshot,
            QuestCandidateRef candidate,
            SpecialOrderProgressRef? order,
            StrategyCommitmentLedger? commitmentLedger)
        {
            if (order is null ||
                candidate.SelectedObjectiveIndex < 0 ||
                candidate.SelectedObjectiveIndex >= order.Objectives.Length)
            {
                return new[] { BlockedQuestCandidate(snapshot, candidate, "special_order_selected_objective_not_found") };
            }

            var objective = order.Objectives[candidate.SelectedObjectiveIndex];
            var fields = objective.PerTypeFields;
            if (fields is null || !fields.Available)
            {
                return new[]
                {
                    BlockedQuestCandidate(
                        snapshot,
                        candidate,
                        "special_order_objective_fields_unavailable:" + (fields?.UnavailableReason ?? "missing"))
                };
            }
            switch (objective.RuntimeType)
            {
                case "DeliverObjective":
                    return new[]
                    {
                        BindQuestNpcCandidate(
                            snapshot,
                            candidate,
                            fields.TargetName,
                            "offer_item",
                            string.Empty,
                            fields.AcceptableContextTagSets,
                            Math.Max(1, candidate.RequiredTargetCount - candidate.CurrentProgressCount), commitmentLedger)
                    };
                case "CollectObjective":
                    return BindSpecialOrderCollectCandidates(
                        snapshot,
                        candidate,
                        fields,
                        commitmentLedger);
                case "DonateObjective":
                    return new[]
                    {
                        BindSpecialOrderDropBoxCandidate(snapshot, candidate, order, fields, commitmentLedger)
                    };
                case "FishObjective":
                    return BindSpecialOrderFishingCandidates(snapshot, candidate, fields.AcceptableContextTagSets);
                case "GiftObjective":
                    return BindSpecialOrderGiftCandidates(snapshot, candidate, fields, commitmentLedger);
                case "JKScoreObjective":
                    return new[] { BindJunimoKartScoreCandidate(snapshot, candidate) };
                case "ShipObjective":
                    return BindSpecialOrderShippingCandidates(snapshot, candidate, fields.AcceptableContextTagSets);
                case "ReachMineFloorObjective":
                    return BindSpecialOrderMineDepthCandidates(snapshot, candidate, fields.SkullCave, commitmentLedger);
                case "SlayObjective":
                    return BindSpecialOrderSlayCandidates(snapshot, candidate, fields, commitmentLedger);
                default:
                    return new[]
                    {
                        BlockedQuestCandidate(
                            snapshot,
                            candidate,
                            "special_order_objective_binding_not_executable:" + objective.RuntimeType)
                    };
            }
        }

        private IEnumerable<EventCandidate> BindExactFishingCandidate(
            SnapshotEnvelope snapshot,
            QuestCandidateRef quest)
        {
            var candidates = FishingEventCandidateBuilder.Build(snapshot)
                .Where(candidate => candidate.Kind == "catch_fish" && candidate.Available)
                .Where(candidate => FishingCandidateContainsItem(candidate, quest.RequiredItemId))
                .Select(candidate => AttachQuest(candidate, quest))
                .ToArray();
            return candidates.Length > 0
                ? candidates
                : new[] { BlockedQuestCandidate(snapshot, quest, "quest_required_fish_not_available_in_current_fishing_projection") };
        }

        private IEnumerable<EventCandidate> BindOrdinaryItemHarvestCandidates(
            SnapshotEnvelope snapshot,
            QuestCandidateRef quest)
        {
            if (string.IsNullOrWhiteSpace(quest.RequiredItemId))
            {
                return new[] { BlockedQuestCandidate(snapshot, quest, "quest_harvest_item_identity_missing") };
            }

            var candidates = HarvestCropCandidates(snapshot)
                .Where(candidate => candidate.Available)
                .Where(candidate => string.Equals(
                    ReadParameter(candidate.Parameters, "harvest_method"),
                    "Grab",
                    StringComparison.OrdinalIgnoreCase))
                .Where(candidate => QuestHarvestItemMatches(candidate, quest.RequiredItemId))
                .Select(candidate => AttachQuest(
                    candidate,
                    quest,
                    new[]
                    {
                        Parameter("quest_acquisition_target_step", "true"),
                        Parameter("quest_required_item_id", quest.RequiredItemId)
                    }))
                .ToArray();
            return candidates.Length > 0
                ? candidates
                : new[]
                {
                    BlockedQuestCandidate(
                        snapshot,
                        quest,
                        "quest_matching_grab_harvest_not_ready_in_current_farm_projection")
                };
        }

        private static bool QuestHarvestItemMatches(EventCandidate candidate, string requiredItemId)
        {
            if (!requiredItemId.StartsWith("-", StringComparison.Ordinal))
            {
                return ItemIdentityMatches(candidate.ItemId, candidate.QualifiedItemId, requiredItemId);
            }

            return int.TryParse(requiredItemId, NumberStyles.Integer, CultureInfo.InvariantCulture, out var requiredCategory) &&
                int.TryParse(
                    ReadParameter(candidate.Parameters, "harvest_item_category"),
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out var candidateCategory) &&
                candidateCategory == requiredCategory;
        }

        private IEnumerable<EventCandidate> BindSpecialOrderFishingCandidates(
            SnapshotEnvelope snapshot,
            QuestCandidateRef quest,
            string[] contextTagSets)
        {
            if (contextTagSets.Length == 0)
            {
                return new[] { BlockedQuestCandidate(snapshot, quest, "special_order_fish_context_tag_sets_missing") };
            }
            var candidates = FishingEventCandidateBuilder.Build(snapshot)
                .Where(candidate => candidate.Kind == "catch_fish" && candidate.Available)
                .Where(candidate => FishingCandidateMatchesContextTags(candidate, contextTagSets))
                .Select(candidate => AttachQuest(candidate, quest))
                .ToArray();
            return candidates.Length > 0
                ? candidates
                : new[] { BlockedQuestCandidate(snapshot, quest, "special_order_matching_fish_not_available_in_current_fishing_projection") };
        }

        private static bool FishingCandidateMatchesContextTags(
            EventCandidate candidate,
            string[] contextTagSets)
        {
            var distributionJson = ReadParameter(candidate.Parameters, "outcome_distribution_json");
            if (string.IsNullOrWhiteSpace(distributionJson))
            {
                return false;
            }
            try
            {
                using var document = JsonDocument.Parse(distributionJson);
                return document.RootElement.ValueKind == JsonValueKind.Array &&
                    document.RootElement.EnumerateArray().Any(outcome =>
                        string.Equals(
                            ReadString(outcome, "context_tags_projection_status"),
                            "exact_item_get_context_tags",
                            StringComparison.Ordinal) &&
                        QuestContextTagMatcher.Matches(outcome, contextTagSets));
            }
            catch (JsonException)
            {
                return false;
            }
        }

        private EventCandidate BindJunimoKartScoreCandidate(
            SnapshotEnvelope snapshot,
            QuestCandidateRef quest)
        {
            if (!ReadStateFieldBool(snapshot, "player", "has_skull_key"))
            {
                return BlockedQuestCandidate(snapshot, quest, "junimo_kart_skull_key_required");
            }

            const string targetLocation = "Saloon";
            var currentLocation = ReadStateFieldString(snapshot, "player", "location_id");
            if (!string.Equals(currentLocation, targetLocation, StringComparison.OrdinalIgnoreCase))
            {
                return BindQuestLocationRoute(snapshot, quest, targetLocation);
            }

            if (ActiveMenuOpenForCandidate(snapshot))
            {
                return BlockedQuestCandidate(snapshot, quest, "junimo_kart_entry_requires_clear_menu");
            }

            var arcadeTiles = ReadStateFieldValue(snapshot, "current_location", "arcade_action_tiles");
            if (!arcadeTiles.HasValue || arcadeTiles.Value.ValueKind != JsonValueKind.Array)
            {
                return BlockedQuestCandidate(snapshot, quest, "current_location_arcade_action_tiles_unavailable");
            }

            foreach (var tile in arcadeTiles.Value.EnumerateArray())
            {
                if (tile.ValueKind != JsonValueKind.Object ||
                    !string.Equals(ReadString(tile, "action_type"), "Arcade_Minecart", StringComparison.Ordinal) ||
                    ReadBool(tile, "unlocked") != true)
                {
                    continue;
                }

                var actionX = ReadInt(tile, "tile_x");
                var actionY = ReadInt(tile, "tile_y");
                var stand = FindBestStandTile(snapshot, actionX, actionY);
                if (stand is null)
                {
                    return BlockedQuestCandidate(snapshot, quest, "junimo_kart_arcade_has_no_reachable_stand_tile");
                }

                var distance = Math.Abs(ReadStateFieldInt(snapshot, "player", "tile_x") - stand.X) +
                    Math.Abs(ReadStateFieldInt(snapshot, "player", "tile_y") - stand.Y);
                return AttachQuest(new EventCandidate
                {
                    CandidateId = "junimo_kart:" + currentLocation + ":" + actionX + "," + actionY,
                    Kind = "play_junimo_kart",
                    Available = true,
                    LocationId = currentLocation,
                    TileX = actionX,
                    TileY = actionY,
                    ExpectedEffect = "timed_equivalent_or_native_perfect_MineCart_score_submitted_at_or_above=" + quest.RequiredTargetCount,
                    EstimatedTicks = Math.Max(54000, distance * 60 + 54000),
                    EnergyCost = 0,
                    AvailabilityClass = "typed_junimo_kart_endless_with_training_equivalent",
                    AllowedNow = true,
                    AllowedToday = true,
                    Parameters = new[]
                    {
                        Parameter("stand_tile_x", stand.X.ToString(CultureInfo.InvariantCulture)),
                        Parameter("stand_tile_y", stand.Y.ToString(CultureInfo.InvariantCulture)),
                        Parameter("target_tile_x", actionX.ToString(CultureInfo.InvariantCulture)),
                        Parameter("target_tile_y", actionY.ToString(CultureInfo.InvariantCulture)),
                        Parameter("expected_action_type", "Arcade_Minecart"),
                        Parameter("expected_dialogue_key", "MinecartGame"),
                        Parameter("dialogue_response_key", "Endless"),
                        Parameter("minigame_id", "MineCart"),
                        Parameter("minigame_mode", "2"),
                        Parameter("minigame_target_score", quest.RequiredTargetCount.ToString(CultureInfo.InvariantCulture)),
                        Parameter("minigame_max_attempts", "8"),
                        Parameter("minigame_default_execution_strategy", "timed_equivalent"),
                        Parameter("minigame_equivalent_duration_ticks", "54000"),
                        Parameter("minigame_native_perfect_available", "true"),
                        Parameter("max_movement_tiles", Math.Max(1, distance + 16).ToString(CultureInfo.InvariantCulture))
                    }
                }, quest);
            }

            return BlockedQuestCandidate(snapshot, quest, "junimo_kart_arcade_action_not_present_in_loaded_saloon_map");
        }

        private static bool FishingCandidateContainsItem(
            EventCandidate candidate,
            string requiredItemId)
        {
            var qualifiedRequired = requiredItemId.StartsWith("(", StringComparison.Ordinal)
                ? requiredItemId
                : "(O)" + requiredItemId;
            try
            {
                var possibleIdsJson = ReadParameter(
                    candidate.Parameters,
                    "possible_qualified_item_ids_json");
                var possibleIds = JsonSerializer.Deserialize<string[]>(possibleIdsJson) ??
                    Array.Empty<string>();
                return possibleIds.Contains(
                    qualifiedRequired,
                    StringComparer.OrdinalIgnoreCase);
            }
            catch (JsonException)
            {
                return false;
            }
        }

        private IEnumerable<EventCandidate> BindSpecialOrderGiftCandidates(
            SnapshotEnvelope snapshot,
            QuestCandidateRef quest,
            PerTypeObjectiveFields fields,
            StrategyCommitmentLedger? ledger)
        {
            if (fields.AcceptableContextTagSets.Length == 0)
            {
                return new[] { BlockedQuestCandidate(snapshot, quest, "special_order_gift_context_tag_sets_missing") };
            }
            if (!QuestGiftObjectiveMatcher.IsKnownMinimumLikeLevel(fields.MinimumLikeLevel))
            {
                return new[] { BlockedQuestCandidate(snapshot, quest, "special_order_gift_minimum_like_level_unknown") };
            }

            var inventory = ReadStateFieldValue(snapshot, "player", "inventory");
            if (!inventory.HasValue || inventory.Value.ValueKind != JsonValueKind.Array)
            {
                return new[] { BlockedQuestCandidate(snapshot, quest, "player_inventory_unavailable_for_special_order_gift") };
            }

            var currentLocation = ReadStateFieldString(snapshot, "player", "location_id");
            var routeCandidates = RouteConnectorCandidates(snapshot, int.MaxValue)
                .Where(candidate => candidate.Kind == "route_connector_tile")
                .ToArray();
            var matches = new List<EventCandidate>();
            var routeTo = SocialRouteLookup(snapshot, currentLocation, routeCandidates);
            string[]? unavailable = null;
            foreach (var socialGift in SocialCandidateBuilder.Build(snapshot, "social.gift_npc", int.MaxValue))
            {
                var slotText = ReadParameter(socialGift.Parameters, "slot_index");
                var slotIndex = int.TryParse(
                    slotText,
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out var parsedSlot)
                        ? parsedSlot
                        : (int?)null;
                var inventoryItem = slotIndex.HasValue
                    ? inventory.Value.EnumerateArray().FirstOrDefault(item =>
                        item.ValueKind == JsonValueKind.Object &&
                        ReadInt(item, "slot_index") == slotIndex.Value &&
                        ReadBool(item, "is_empty") != true)
                    : default;
                if (inventoryItem.ValueKind != JsonValueKind.Object ||
                    !QuestContextTagMatcher.Matches(inventoryItem, fields.AcceptableContextTagSets) ||
                    !QuestGiftObjectiveMatcher.MeetsMinimumLikeLevel(
                        ReadParameter(socialGift.Parameters, "gift_taste"),
                        fields.MinimumLikeLevel))
                {
                    continue;
                }

                // Each interaction offers one item, not the remaining objective count.
                var reasons = CropSaleStockConsumptionPreflight.Evaluate(
                    "social.gift_npc", socialGift.Parameters, snapshot, ledger);
                if (reasons.Length != 0)
                {
                    unavailable ??= reasons;
                    continue;
                }

                var routed = string.IsNullOrWhiteSpace(socialGift.LocationId) ||
                    string.Equals(socialGift.LocationId, currentLocation, StringComparison.OrdinalIgnoreCase)
                        ? socialGift
                        : SocialRouteCandidate(
                            "quest.advance",
                            socialGift,
                            currentLocation,
                            routeTo(socialGift.LocationId));
                var extra = new List<SmallModelActionParameter>
                {
                    Parameter("quest_interaction_kind", "gift"),
                    Parameter("quest_gift_minimum_like_level", fields.MinimumLikeLevel),
                    Parameter(
                        "quest_gift_acceptable_context_tag_sets_json",
                        JsonSerializer.Serialize(fields.AcceptableContextTagSets))
                };
                if (routed.Kind == "route_connector_tile")
                {
                    extra.Add(Parameter("continuation.option_id", "quest.advance"));
                    extra.Add(Parameter("continuation.quest_candidate_id", quest.CandidateId));
                    extra.Add(Parameter("continuation.npc_name", ReadParameter(socialGift.Parameters, "npc_name")));
                    extra.Add(Parameter("continuation.target_location", socialGift.LocationId));
                    extra.Add(Parameter("continuation.slot_index", ReadParameter(socialGift.Parameters, "slot_index")));
                    extra.Add(Parameter("continuation.qualified_item_id", ReadParameter(socialGift.Parameters, "qualified_item_id")));
                }

                matches.Add(AttachQuest(
                    routed.Kind == "route_connector_tile"
                        ? routed
                        : CloneCandidate(routed, kind: "quest_npc_interaction"),
                    quest,
                    extra));
                if (matches.Count >= 64)
                {
                    break;
                }
            }

            return matches.Count > 0
                ? matches
                : new[] { BlockedQuestCandidate(snapshot, quest, unavailable ?? ["special_order_matching_gift_not_available"]) };
        }

        private EventCandidate BindBasicQuestLocationEventRoute(
            SnapshotEnvelope snapshot,
            QuestCandidateRef quest)
        {
            if (!VanillaBasicQuestEventRouteCatalog.TryGet(
                    quest.QuestId,
                    quest.RuntimeType,
                    out var route) ||
                !string.Equals(
                    quest.RequiredTargetLocation,
                    route.TargetLocation,
                    StringComparison.Ordinal))
            {
                return BlockedQuestCandidate(
                    snapshot,
                    quest,
                    "basic_quest_event_route_authority_missing");
            }

            var currentTime = ReadStateFieldInt(snapshot, "time", "time");
            if (currentTime < route.StartTimeInclusive ||
                currentTime > route.EndTimeInclusive)
            {
                return BlockedQuestCandidate(
                    snapshot,
                    quest,
                    "basic_quest_event_time_window_closed:" + currentTime);
            }

            var mailReceived = ReadStateFieldValue(
                snapshot,
                "quests",
                "mail_received");
            if (!mailReceived.HasValue ||
                mailReceived.Value.ValueKind != JsonValueKind.Array ||
                !mailReceived.Value.EnumerateArray().Any(value =>
                    value.ValueKind == JsonValueKind.String &&
                    string.Equals(
                        value.GetString(),
                        route.RequiredMailId,
                        StringComparison.Ordinal)))
            {
                return BlockedQuestCandidate(
                    snapshot,
                    quest,
                    "basic_quest_event_required_mail_missing:" +
                    route.RequiredMailId);
            }

            return BindQuestLocationRoute(
                snapshot,
                quest,
                route.TargetLocation,
                new[]
                {
                    Parameter("quest_event_id", route.EventId),
                    Parameter(
                        "quest_event_required_mail_id",
                        route.RequiredMailId),
                    Parameter(
                        "quest_event_start_time_inclusive",
                        route.StartTimeInclusive.ToString(
                            CultureInfo.InvariantCulture)),
                    Parameter(
                        "quest_event_end_time_inclusive",
                        route.EndTimeInclusive.ToString(
                            CultureInfo.InvariantCulture)),
                    Parameter("quest_event_source_asset", route.SourceAsset),
                    Parameter("quest_event_source_key", route.SourceKey),
                    Parameter(
                        "quest_event_script_sha256",
                        route.ScriptSha256)
                });
        }

        private EventCandidate BindQuestLocationRoute(
            SnapshotEnvelope snapshot,
            QuestCandidateRef quest,
            string targetLocation,
            IEnumerable<SmallModelActionParameter>? authorityParameters = null)
        {
            var currentLocation = ReadStateFieldString(snapshot, "player", "location_id");
            if (string.IsNullOrWhiteSpace(targetLocation))
            {
                return BlockedQuestCandidate(snapshot, quest, "quest_target_location_missing");
            }
            if (string.Equals(currentLocation, targetLocation, StringComparison.OrdinalIgnoreCase))
            {
                return BlockedQuestCandidate(snapshot, quest, "quest_target_location_already_reached_requires_fresh_native_quest_snapshot");
            }

            var routeCandidates = RouteConnectorCandidates(snapshot, int.MaxValue)
                .Where(candidate => candidate.Kind == "route_connector_tile")
                .ToArray();
            var plan = FindResolvedRoutePlan(snapshot, currentLocation, targetLocation, routeCandidates);
            if (plan?.FirstActionCandidate is null)
            {
                return BlockedQuestCandidate(snapshot, quest, "quest_target_location_route_unavailable:" + targetLocation);
            }

            var parameters = new List<SmallModelActionParameter>
            {
                Parameter("quest_target_location", targetLocation),
                Parameter(
                    "quest_route_remaining_connector_count",
                    plan.Path.Length.ToString(CultureInfo.InvariantCulture))
            };
            if (authorityParameters is not null)
                parameters.AddRange(authorityParameters);

            return AttachQuest(
                plan.FirstActionCandidate,
                quest,
                parameters);
        }

        private EventCandidate BindQuestNpcCandidate(
            SnapshotEnvelope snapshot,
            QuestCandidateRef quest,
            string npcName,
            string interactionKind,
            string exactItemId,
            string[]? contextTagSets,
            int requiredStack = 1,
            StrategyCommitmentLedger? ledger = null,
            EventCandidate? contact = null)
        {
            if (string.IsNullOrWhiteSpace(npcName))
            {
                return BlockedQuestCandidate(snapshot, quest, "quest_target_npc_missing");
            }

            JsonElement? inventoryItem = null;
            if (interactionKind == "offer_item")
            {
                inventoryItem = FindQuestInventoryItem(snapshot, exactItemId, contextTagSets, requiredStack,
                    canConsume: item => CanDeliver(snapshot, ledger, item, requiredStack));
                if (!inventoryItem.HasValue)
                {
                    return BlockedQuestCandidate(snapshot, quest, "quest_matching_inventory_item_not_available");
                }
            }

            var social = contact ?? SocialCandidates(
                    snapshot,
                    "social.talk_npc",
                    Array.Empty<string>(),
                    Array.Empty<SmallModelActionParameter>())
                .FirstOrDefault(candidate =>
                    string.Equals(ReadParameter(candidate.Parameters, "npc_name"), npcName, StringComparison.OrdinalIgnoreCase));
            if (social is null)
            {
                return BlockedQuestCandidate(snapshot, quest, "quest_target_npc_not_in_transparent_social_projection:" + npcName);
            }

            var extra = new List<SmallModelActionParameter>
            {
                Parameter("quest_interaction_kind", interactionKind)
            };
            if (inventoryItem.HasValue)
            {
                extra.Add(Parameter("slot_index", ReadInt(inventoryItem.Value, "slot_index").ToString(CultureInfo.InvariantCulture)));
                extra.Add(Parameter("item_id", ReadString(inventoryItem.Value, "item_id")));
                extra.Add(Parameter("qualified_item_id", ReadString(inventoryItem.Value, "qualified_item_id")));
                extra.Add(Parameter("item_stack_before", ReadInt(inventoryItem.Value, "stack").ToString(CultureInfo.InvariantCulture)));
            }
            if (social.Kind == "route_connector_tile")
            {
                extra.Add(Parameter("continuation.option_id", "quest.advance"));
                extra.Add(Parameter("continuation.quest_candidate_id", quest.CandidateId));
                extra.Add(Parameter("continuation.npc_name", npcName));
                extra.Add(Parameter("continuation.target_location", social.LocationId));
                if (inventoryItem.HasValue)
                {
                    extra.Add(Parameter("continuation.slot_index", ReadInt(inventoryItem.Value, "slot_index").ToString(CultureInfo.InvariantCulture)));
                    extra.Add(Parameter("continuation.qualified_item_id", ReadString(inventoryItem.Value, "qualified_item_id")));
                    extra.Add(Parameter("continuation.item_stack_before", ReadInt(inventoryItem.Value, "stack").ToString(CultureInfo.InvariantCulture)));
                }
            }

            var kind = social.Kind == "social_talk_current"
                ? "quest_npc_interaction"
                : social.Kind;
            var terminal = social;
            if (interactionKind == "offer_item" && social.Kind == "social_talk_current")
            {
                var terminalBlockReasons = social.BlockReasons
                    .Where(reason => !string.Equals(
                        reason,
                        "social_talk_active_object_must_be_cleared_first",
                        StringComparison.Ordinal))
                    .ToArray();
                terminal = CloneCandidate(
                    social,
                    available: terminalBlockReasons.Length == 0,
                    availabilityClass: terminalBlockReasons.Length == 0
                        ? "current_state_complete"
                        : "current_state_blocked_with_diagnostics",
                    blockReasons: terminalBlockReasons);
            }

            return AttachQuest(CloneCandidate(terminal, kind: kind), quest, extra);
        }

        private IEnumerable<EventCandidate> BindSpecialOrderShippingCandidates(
            SnapshotEnvelope snapshot,
            QuestCandidateRef quest,
            string[] contextTagSets)
        {
            var inventory = ReadStateFieldValue(snapshot, "player", "inventory");
            if (!inventory.HasValue || inventory.Value.ValueKind != JsonValueKind.Array)
            {
                return new[] { BlockedQuestCandidate(snapshot, quest, "player_inventory_unavailable_for_special_order_shipping") };
            }

            var matchingSlots = inventory.Value.EnumerateArray()
                .Where(item => item.ValueKind == JsonValueKind.Object && ReadBool(item, "is_empty") != true)
                .Where(item => QuestContextTagMatcher.Matches(item, contextTagSets))
                .Select(item => ReadInt(item, "slot_index"))
                .ToHashSet();
            var candidates = ShipCandidates(snapshot)
                .Where(candidate => candidate.SlotIndex.HasValue && matchingSlots.Contains(candidate.SlotIndex.Value))
                .Select(candidate => AttachQuest(candidate, quest))
                .ToArray();
            return candidates.Length > 0
                ? candidates
                : new[] { BlockedQuestCandidate(snapshot, quest, "special_order_shippable_matching_item_not_available") };
        }

        private EventCandidate BindSpecialOrderDropBoxCandidate(
            SnapshotEnvelope snapshot,
            QuestCandidateRef quest,
            SpecialOrderProgressRef order,
            PerTypeObjectiveFields fields,
            StrategyCommitmentLedger? ledger)
        {
            if (string.IsNullOrWhiteSpace(fields.DropBox))
            {
                return BlockedQuestCandidate(snapshot, quest, "special_order_drop_box_id_missing");
            }

            var targetLocation = !string.IsNullOrWhiteSpace(fields.ResolvedDropBoxGameLocation)
                ? fields.ResolvedDropBoxGameLocation
                : fields.DropBoxGameLocation;
            if (string.IsNullOrWhiteSpace(targetLocation))
            {
                return BlockedQuestCandidate(snapshot, quest, "special_order_drop_box_location_missing");
            }

            var inventoryItem = FindQuestInventoryItem(
                snapshot,
                string.Empty,
                fields.AcceptableContextTagSets,
                1,
                QuestContextTagMatcher.MatchesDonateObjective,
                item => CanDeliver(snapshot, ledger, item, QuestContextTagMatcher.AcceptedDonationCount(order, item)));
            if (!inventoryItem.HasValue)
            {
                return BlockedQuestCandidate(snapshot, quest, "special_order_drop_box_matching_inventory_item_not_available");
            }

            var slotIndex = ReadInt(inventoryItem.Value, "slot_index");
            var qualifiedItemId = ReadString(inventoryItem.Value, "qualified_item_id");
            var itemStack = ReadInt(inventoryItem.Value, "stack");
            var expectedAcceptedCount = QuestContextTagMatcher.AcceptedDonationCount(order, inventoryItem.Value);
            if (expectedAcceptedCount <= 0)
            {
                return BlockedQuestCandidate(snapshot, quest, "special_order_drop_box_native_accept_capacity_zero");
            }

            var currentLocation = ReadStateFieldString(snapshot, "player", "location_id");
            if (!string.Equals(currentLocation, targetLocation, StringComparison.OrdinalIgnoreCase))
            {
                var routeCandidates = RouteConnectorCandidates(snapshot, int.MaxValue)
                    .Where(candidate => candidate.Kind == "route_connector_tile")
                    .ToArray();
                var route = FindResolvedRoutePlan(snapshot, currentLocation, targetLocation, routeCandidates);
                if (route?.FirstActionCandidate is null)
                {
                    return BlockedQuestCandidate(snapshot, quest, "special_order_drop_box_route_unavailable:" + targetLocation);
                }

                return AttachQuest(
                    route.FirstActionCandidate,
                    quest,
                    new[]
                    {
                        Parameter("continuation.option_id", "quest.advance"),
                        Parameter("continuation.quest_candidate_id", quest.CandidateId),
                        Parameter("continuation.target_location", targetLocation),
                        Parameter("continuation.slot_index", slotIndex.ToString(CultureInfo.InvariantCulture)),
                        Parameter("continuation.qualified_item_id", qualifiedItemId),
                        Parameter("continuation.item_stack_before", itemStack.ToString(CultureInfo.InvariantCulture)),
                        Parameter("quest_drop_box_expected_accepted_count", expectedAcceptedCount.ToString(CultureInfo.InvariantCulture)),
                        Parameter("quest_drop_box_id", fields.DropBox),
                        Parameter("quest_drop_box_target_location", targetLocation),
                        Parameter("quest_route_remaining_connector_count", route.Path.Length.ToString(CultureInfo.InvariantCulture))
                    });
            }

            var actionTiles = ReadStateFieldValue(snapshot, "current_location", "drop_box_action_tiles");
            if (!actionTiles.HasValue || actionTiles.Value.ValueKind != JsonValueKind.Array)
            {
                return BlockedQuestCandidate(snapshot, quest, "current_location_drop_box_action_tiles_unavailable");
            }

            JsonElement? selectedAction = null;
            CandidateTile? selectedStand = null;
            var matchingActionFound = false;
            var playerX = ReadStateFieldInt(snapshot, "player", "tile_x");
            var playerY = ReadStateFieldInt(snapshot, "player", "tile_y");
            var bestDistance = int.MaxValue;
            foreach (var action in actionTiles.Value.EnumerateArray())
            {
                if (action.ValueKind != JsonValueKind.Object ||
                    !string.Equals(ReadString(action, "box_id"), fields.DropBox, StringComparison.Ordinal))
                {
                    continue;
                }

                matchingActionFound = true;
                var actionX = ReadInt(action, "tile_x");
                var actionY = ReadInt(action, "tile_y");
                var stand = FindBestStandTile(snapshot, actionX, actionY);
                if (stand is null)
                {
                    continue;
                }

                var distance = Math.Abs(playerX - stand.X) + Math.Abs(playerY - stand.Y);
                if (distance < bestDistance)
                {
                    selectedAction = action.Clone();
                    selectedStand = stand;
                    bestDistance = distance;
                }
            }

            if (!matchingActionFound)
            {
                return BlockedQuestCandidate(snapshot, quest, "matching_drop_box_action_tile_not_found:" + fields.DropBox);
            }
            if (!selectedAction.HasValue || selectedStand is null)
            {
                var grid = ReadStateFieldValue(snapshot, "locations", "collision_grid");
                if (grid is not { ValueKind: JsonValueKind.Object } collisionGrid ||
                    ReadInt(collisionGrid, "width") <= 0 ||
                    ReadInt(collisionGrid, "height") <= 0)
                {
                    return BlockedQuestCandidate(snapshot, quest, "current_location_drop_box_collision_grid_unavailable");
                }

                return BlockedQuestCandidate(snapshot, quest, "matching_drop_box_action_tile_has_no_stand_tile:" + fields.DropBox);
            }

            var targetX = ReadInt(selectedAction.Value, "tile_x");
            var targetY = ReadInt(selectedAction.Value, "tile_y");
            var source = new EventCandidate
            {
                CandidateId = "quest_drop_box:" + quest.QuestKey + ":" + quest.SelectedObjectiveIndex,
                Kind = "quest_drop_box_donation",
                Available = true,
                LocationId = currentLocation,
                TileX = targetX,
                TileY = targetY,
                ItemId = ReadString(inventoryItem.Value, "item_id"),
                QualifiedItemId = qualifiedItemId,
                SlotIndex = slotIndex,
                Quantity = expectedAcceptedCount,
                AvailableStack = itemStack,
                ExpectedEffect = "special_order.drop_box=" + fields.DropBox +
                    ";native_accepted_count=" + expectedAcceptedCount +
                    ";selected_objective_progress_increases=true",
                EstimatedTicks = Math.Max(120, bestDistance * 12 + 120),
                EnergyCost = 0,
                AvailabilityClass = "typed_special_order_drop_box_native_menu",
                AllowedNow = true,
                AllowedToday = true,
                Parameters = new[]
                {
                    Parameter("quest_drop_box_id", fields.DropBox),
                    Parameter("quest_drop_box_target_location", targetLocation),
                    Parameter("target_tile_x", targetX.ToString(CultureInfo.InvariantCulture)),
                    Parameter("target_tile_y", targetY.ToString(CultureInfo.InvariantCulture)),
                    Parameter("stand_tile_x", selectedStand.X.ToString(CultureInfo.InvariantCulture)),
                    Parameter("stand_tile_y", selectedStand.Y.ToString(CultureInfo.InvariantCulture)),
                    Parameter("route_distance_tiles", bestDistance.ToString(CultureInfo.InvariantCulture)),
                    Parameter("max_movement_tiles", Math.Max(1, bestDistance + 16).ToString(CultureInfo.InvariantCulture)),
                    Parameter("slot_index", slotIndex.ToString(CultureInfo.InvariantCulture)),
                    Parameter("item_id", ReadString(inventoryItem.Value, "item_id")),
                    Parameter("qualified_item_id", qualifiedItemId),
                    Parameter("item_stack_before", itemStack.ToString(CultureInfo.InvariantCulture)),
                    Parameter("quest_drop_box_expected_accepted_count", expectedAcceptedCount.ToString(CultureInfo.InvariantCulture)),
                    Parameter("quest_drop_box_native_action", ReadString(selectedAction.Value, "action"))
                }
            };
            return AttachQuest(source, quest);
        }

        private static IEnumerable<EventCandidate> BindSpecialOrderMineDepthCandidates(
            SnapshotEnvelope snapshot,
            QuestCandidateRef quest,
            bool skullCave,
            StrategyCommitmentLedger? commitmentLedger)
        {
            var parameters = new[]
            {
                Parameter("target_depth", (skullCave ? quest.RequiredTargetCount + 120 : quest.RequiredTargetCount).ToString(CultureInfo.InvariantCulture)),
                Parameter("target_location_family", skullCave ? "skull_cavern" : "ordinary_mines"),
                Parameter("latest_exit_time", "2400"),
                Parameter("minimum_reserve_health", "1")
            };
            var candidates = MiningReachDepthCandidateBuilder.Build(snapshot, parameters, commitmentLedger)
                .Select(candidate => AttachQuest(candidate, quest))
                .ToArray();
            return candidates.Length > 0
                ? candidates
                : new[] { BlockedQuestCandidate(snapshot, quest, "special_order_mining_state_not_available") };
        }

        private static IEnumerable<EventCandidate> BindOrdinarySlayCandidates(
            SnapshotEnvelope snapshot,
            QuestCandidateRef quest,
            QuestProgressRef liveQuest,
            StrategyCommitmentLedger? commitmentLedger)
        {
            var targetName = liveQuest.PerTypeFields?.MonsterName ?? string.Empty;
            if (string.IsNullOrWhiteSpace(targetName))
            {
                return new[] { BlockedQuestCandidate(snapshot, quest, "quest_target_monster_name_missing") };
            }

            var candidates = MiningSlayMonsterCandidateBuilder.Build(
                    snapshot,
                    new[] { targetName },
                    "ordinary_mines",
                    matchAnySlimeName: string.Equals(liveQuest.Id, "15", StringComparison.Ordinal),
                    ignoreFarmMonsters: liveQuest.PerTypeFields?.IgnoreFarmMonsters ?? true, commitmentLedger)
                .Select(candidate => AttachQuest(candidate, quest))
                .ToArray();
            return candidates.Length > 0
                ? candidates
                : new[] { BlockedQuestCandidate(snapshot, quest, "ordinary_slay_mining_state_not_available") };
        }

        private static IEnumerable<EventCandidate> BindSpecialOrderSlayCandidates(
            SnapshotEnvelope snapshot,
            QuestCandidateRef quest,
            PerTypeObjectiveFields fields,
            StrategyCommitmentLedger? commitmentLedger)
        {
            if (fields.TargetNames.Length == 0)
            {
                return new[] { BlockedQuestCandidate(snapshot, quest, "special_order_target_monster_names_missing") };
            }

            var targetFamily = MiningSlayMonsterCandidateBuilder.ResolveSpecialOrderLocationFamily(quest.QuestKey);
            if (string.IsNullOrWhiteSpace(targetFamily))
            {
                return new[]
                {
                    BlockedQuestCandidate(
                        snapshot,
                        quest,
                        "special_order_target_monster_location_family_unresolved:" + quest.QuestKey)
                };
            }

            var candidates = MiningSlayMonsterCandidateBuilder.Build(
                    snapshot,
                    fields.TargetNames,
                    targetFamily,
                    matchAnySlimeName: false,
                    ignoreFarmMonsters: fields.IgnoreFarmMonsters, commitmentLedger)
                .Select(candidate => AttachQuest(candidate, quest))
                .ToArray();
            return candidates.Length > 0
                ? candidates
                : new[] { BlockedQuestCandidate(snapshot, quest, "special_order_slay_mining_state_not_available") };
        }

        private static bool CanDeliver(SnapshotEnvelope snapshot, StrategyCommitmentLedger? ledger, JsonElement item, int quantity) =>
            DonationMaterialSupply.Allows(snapshot, ledger, NullableReadInt(item, "slot_index"),
                ReadString(item, "qualified_item_id"), NullableReadInt(item, "stack"), quantity, NullableReadInt(item, "quality"));

        private static JsonElement? FindQuestInventoryItem(
            SnapshotEnvelope snapshot,
            string exactItemId,
            string[]? contextTagSets,
            int requiredStack,
            Func<JsonElement, string[], bool>? contextTagMatcher = null,
            Func<JsonElement, bool>? canConsume = null)
        {
            var inventory = ReadStateFieldValue(snapshot, "player", "inventory");
            if (!inventory.HasValue || inventory.Value.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            foreach (var item in inventory.Value.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object ||
                    ReadBool(item, "is_empty") == true ||
                    ReadInt(item, "stack") < Math.Max(1, requiredStack))
                {
                    continue;
                }

                var matches = !string.IsNullOrWhiteSpace(exactItemId) &&
                    ItemIdentityMatches(ReadString(item, "item_id"), ReadString(item, "qualified_item_id"), exactItemId) ||
                    contextTagSets is { Length: > 0 } &&
                    (contextTagMatcher ?? QuestContextTagMatcher.Matches)(item, contextTagSets);
                if (matches && (canConsume is null || canConsume(item)))
                {
                    return item.Clone();
                }
            }

            return null;
        }

        private static bool ItemIdentityMatches(string itemId, string qualifiedItemId, string required)
        {
            if (string.IsNullOrWhiteSpace(required))
            {
                return false;
            }
            var normalized = required.StartsWith("(O)", StringComparison.Ordinal) ? required[3..] : required;
            return string.Equals(itemId, required, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(itemId, normalized, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(qualifiedItemId, required, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(qualifiedItemId, "(O)" + normalized, StringComparison.OrdinalIgnoreCase);
        }

        private static EventCandidate AttachQuest(
            EventCandidate source,
            QuestCandidateRef quest,
            IEnumerable<SmallModelActionParameter>? extra = null)
        {
            var names = new HashSet<string>(StringComparer.Ordinal)
            {
                "quest_candidate_id", "quest_family", "quest_id", "quest_key",
                "quest_runtime_type", "quest_next_action", "quest_objective_index",
                "quest_expected_current_count", "quest_expected_target_count"
            };
            if (extra is not null)
            {
                foreach (var parameter in extra)
                {
                    names.Add(parameter.Name);
                }
            }

            var parameters = source.Parameters
                .Where(parameter => !names.Contains(parameter.Name))
                .Concat(new[]
                {
                    Parameter("quest_candidate_id", quest.CandidateId),
                    Parameter("quest_family", quest.Family),
                    Parameter("quest_id", quest.QuestId),
                    Parameter("quest_key", quest.QuestKey),
                    Parameter("quest_runtime_type", quest.RuntimeType),
                    Parameter("quest_next_action", quest.NextActionCategory),
                    Parameter("quest_objective_index", quest.SelectedObjectiveIndex.ToString(CultureInfo.InvariantCulture)),
                    Parameter("quest_expected_current_count", quest.CurrentProgressCount.ToString(CultureInfo.InvariantCulture)),
                    Parameter("quest_expected_target_count", quest.RequiredTargetCount.ToString(CultureInfo.InvariantCulture))
                })
                .Concat(extra ?? Array.Empty<SmallModelActionParameter>())
                .ToArray();
            return CloneCandidate(
                source,
                candidateId: quest.CandidateId + ":bound:" + source.CandidateId,
                expectedEffect: source.ExpectedEffect + ";quest_candidate_id=" + quest.CandidateId +
                    ";quest_next_action=" + quest.NextActionCategory,
                parameters: parameters);
        }

        private static EventCandidate BlockedQuestCandidate(
            SnapshotEnvelope snapshot,
            QuestCandidateRef quest,
            params string[] reasons)
        {
            return new EventCandidate
            {
                CandidateId = quest.CandidateId,
                Kind = quest.Family == "special_order" ? "special_order_candidate" : "quest_candidate",
                Available = false,
                LocationId = ReadStateFieldString(snapshot, "player", "location_id"),
                ExpectedEffect = "quest_candidate_family=" + quest.Family +
                    ";runtime_type=" + quest.RuntimeType +
                    ";next_action=" + quest.NextActionCategory +
                    ";target_count=" + quest.RequiredTargetCount +
                    ";current_count=" + quest.CurrentProgressCount,
                EstimatedTicks = -1,
                EnergyCost = -1,
                AvailabilityClass = "typed_quest_objective_blocked",
                BlockReasons = quest.BlockedDiagnostics
                    .Concat(reasons)
                    .Where(reason => !string.IsNullOrWhiteSpace(reason))
                    .Distinct(StringComparer.Ordinal)
                    .ToArray(),
                Parameters = AttachQuestParameters(quest)
            };
        }

        private static SmallModelActionParameter[] AttachQuestParameters(QuestCandidateRef quest)
        {
            return new[]
            {
                Parameter("quest_candidate_id", quest.CandidateId),
                Parameter("quest_family", quest.Family),
                Parameter("quest_id", quest.QuestId),
                Parameter("quest_key", quest.QuestKey),
                Parameter("quest_runtime_type", quest.RuntimeType),
                Parameter("quest_next_action", quest.NextActionCategory),
                Parameter("quest_objective_index", quest.SelectedObjectiveIndex.ToString(CultureInfo.InvariantCulture)),
                Parameter("quest_expected_current_count", quest.CurrentProgressCount.ToString(CultureInfo.InvariantCulture)),
                Parameter("quest_expected_target_count", quest.RequiredTargetCount.ToString(CultureInfo.InvariantCulture)),
                Parameter("planning_eligible", "true")
            };
        }

        private static EventCandidate CloneCandidate(
            EventCandidate source,
            string? candidateId = null,
            string? kind = null,
            string? expectedEffect = null,
            SmallModelActionParameter[]? parameters = null,
            bool? available = null,
            string? availabilityClass = null,
            string[]? blockReasons = null,
            bool? allowedNow = null,
            bool? allowedToday = null)
        {
            return new EventCandidate
            {
                CandidateId = candidateId ?? source.CandidateId,
                Kind = kind ?? source.Kind,
                Available = available ?? source.Available,
                LocationId = source.LocationId,
                TileX = source.TileX,
                TileY = source.TileY,
                ExpectedEffect = expectedEffect ?? source.ExpectedEffect,
                ItemId = source.ItemId,
                QualifiedItemId = source.QualifiedItemId,
                DisplayName = source.DisplayName,
                SlotIndex = source.SlotIndex,
                Quantity = source.Quantity,
                ShopId = source.ShopId,
                UnitPrice = source.UnitPrice,
                TotalValue = source.TotalValue,
                EstimatedTicks = source.EstimatedTicks,
                EnergyCost = source.EnergyCost,
                AvailabilityClass = availabilityClass ?? source.AvailabilityClass,
                AllowedNow = allowedNow ?? source.AllowedNow,
                AllowedToday = allowedToday ?? source.AllowedToday,
                NextOpenTime = source.NextOpenTime,
                EffectiveOpenTime = source.EffectiveOpenTime,
                ClosesAt = source.ClosesAt,
                WaitCost = source.WaitCost,
                GateReasons = source.GateReasons,
                BlockReasons = blockReasons ?? source.BlockReasons,
                Parameters = parameters ?? source.Parameters,
                CanShip = source.CanShip,
                FullShipmentKnown = source.FullShipmentKnown,
                FullShipmentEligible = source.FullShipmentEligible,
                FullShipmentCurrentShippedCount = source.FullShipmentCurrentShippedCount,
                FullShipmentAlreadyShipped = source.FullShipmentAlreadyShipped,
                FullShipmentContributes = source.FullShipmentContributes,
                AvailableStack = source.AvailableStack
            };
        }
    }
}
