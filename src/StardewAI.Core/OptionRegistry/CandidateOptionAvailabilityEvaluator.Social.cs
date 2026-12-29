using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Core.Execution;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.Strategy;
using StardewAI.Core.Training;
using StardewAI.Core.Verifier;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.OptionRegistry
{
    public sealed partial class CandidateOptionAvailabilityEvaluator
    {
        internal const int MaxSocialContinuationRetryCount = 12;
        internal const int SocialContinuationRetryTicks = 600;

        // Only the fresh autonomous baseline gets current-map eligibility. This is neither a
        // calibrated contact window nor permission to bypass the joint calendar or native rebind.
        private static void AdmitCurrentTeacherContacts(SnapshotEnvelope snapshot, OptionAvailabilityEnvelope availability)
        {
            bool Known(string section, string field) => ReadableStatus(ReadStateFieldStatus(snapshot, section, field));
            var location = ReadStateFieldString(snapshot, "player", "location_id");
            if (string.IsNullOrWhiteSpace(location) || !Known("player", "location_id") ||
                SnapshotGameClockBudgetReader.CurrentTime(snapshot) != availability.CurrentTime ||
                !Known("player", "tile_x") || ReadStateFieldIntOptional(snapshot, "player", "tile_x") is null ||
                !Known("player", "tile_y") || ReadStateFieldIntOptional(snapshot, "player", "tile_y") is null ||
                !Known("locations", "collision_grid") || !Known("locations", "route_action_branch_coverage") ||
                !Known("menus", "active_menu") || !Known("npcs", "social_interaction") ||
                ReadStateFieldValue(snapshot, "npcs", "social_interaction") is not { ValueKind: JsonValueKind.Array } npcs)
                return;

            // A missing coordinate in legacy rows must not be mistaken for an observed zero.
            var observed = npcs.EnumerateArray()
                .Where(row => ReadString(row, "location_id") == location && ReadBool(row, "current_instance_loaded") == true)
                .Select(row => (Name: ReadString(row, "name"), X: ReadIntOptional(row, "tile_x"), Y: ReadIntOptional(row, "tile_y")))
                .Where(row => row.X.HasValue && row.Y.HasValue)
                .ToHashSet();

            // SocialCandidateBuilder already checked the NPC, action and reachable stand;
            // SocialCandidatesCore has applied the current gift supply and reservation checks.
            foreach (var option in availability.Options)
            foreach (var contact in option.SocialCandidates)
            {
                if ((option.OptionId, contact.Kind) is not (("social.talk_npc", "social_talk_current") or
                    ("social.gift_npc", "social_gift_current")) ||
                    !contact.Available || contact.AvailabilityClass != "current_state_complete" ||
                    contact.LocationId != location || ReadParameter(contact.Parameters, "target_location") != location ||
                    contact.TileX is null || contact.TileY is null ||
                    ReadIntParameter(contact.Parameters, "route_distance_tiles") is not >= 0 ||
                    contact.BlockReasons.Length != 0 || contact.GateReasons.Length != 0 ||
                    contact.AllowedNow.HasValue || contact.AllowedToday.HasValue || contact.WaitCost.HasValue ||
                    contact.NextOpenTime.HasValue || contact.EffectiveOpenTime.HasValue || contact.ClosesAt.HasValue ||
                    !observed.Contains((ReadParameter(contact.Parameters, "npc_name") ?? string.Empty,
                        ReadIntParameter(contact.Parameters, "npc_tile_x"), ReadIntParameter(contact.Parameters, "npc_tile_y"))))
                    continue;

                contact.AllowedNow = true;
                contact.AllowedToday = true;
            }
        }

        private EventCandidate[] SocialCandidates(
            SnapshotEnvelope snapshot,
            string optionId,
            string[] missingStateFactors,
            SmallModelActionParameter[] boundParameters) =>
            SocialCandidatesCore(snapshot, optionId, missingStateFactors, boundParameters, null);

        private EventCandidate[] SocialCandidatesCore(SnapshotEnvelope snapshot, string optionId,
            string[] missingStateFactors, SmallModelActionParameter[] boundParameters, StrategyCommitmentLedger? ledger,
            TeacherProductionTradeBudget? trade = null)
        {
            // Quest contacts are rebound from the live objective, not a standalone last-seen NPC.
            if (optionId == "quest.advance") return Array.Empty<EventCandidate>();
            var candidates = missingStateFactors.Any(factor => factor != "npcs.schedules")
                ? Array.Empty<EventCandidate>()
                : SocialCandidateBuilder.Build(snapshot, optionId, int.MaxValue);
            var continuationNpc = ReadParameter(boundParameters, "continuation.npc_name");
            var continuationTarget = ReadParameter(boundParameters, "continuation.target_location");
            bool IsContinuationNpc(EventCandidate candidate) =>
                !string.IsNullOrWhiteSpace(continuationNpc) &&
                string.Equals(ReadParameter(candidate.Parameters, "npc_name"), continuationNpc, StringComparison.OrdinalIgnoreCase);

            if (!string.IsNullOrWhiteSpace(continuationNpc) &&
                !string.IsNullOrWhiteSpace(continuationTarget) &&
                !candidates.Any(IsContinuationNpc))
            {
                candidates = candidates
                    .Concat(new[] { LastObservedSocialContinuationCandidate(optionId, continuationNpc, continuationTarget, boundParameters) })
                    .ToArray();
            }
            if (candidates.Length == 0) return candidates;

            foreach (var candidate in candidates)
            {
                if (optionId == "social.gift_npc") trade?.GuardBundleGift(candidate);
                var reasons = CropSaleStockConsumptionPreflight.Evaluate(optionId, candidate.Parameters, snapshot, ledger);
                if (reasons.Length == 0) continue;
                candidate.Available = false;
                candidate.BlockReasons = candidate.BlockReasons.Concat(reasons).Distinct(StringComparer.Ordinal).ToArray();
            }

            var currentLocation = ReadStateFieldString(snapshot, "player", "location_id");
            var routeCandidates = RouteConnectorCandidates(snapshot, int.MaxValue)
                .Where(candidate => candidate.Kind == "route_connector_tile")
                .ToArray();
            var routeTo = SocialRouteLookup(snapshot, currentLocation, routeCandidates);
            var routed = candidates
                .Select(candidate =>
                    string.IsNullOrWhiteSpace(candidate.LocationId) ||
                    string.Equals(candidate.LocationId, currentLocation, StringComparison.OrdinalIgnoreCase)
                        ? candidate
                        : SocialRouteCandidate(snapshot, optionId, candidate, currentLocation, routeTo(candidate.LocationId)))
                // Keep the locked NPC's real route and gate reasons in the bounded refresh.
                .OrderByDescending(IsContinuationNpc)
                .ThenByDescending(candidate => candidate.Available)
                .ThenBy(candidate => candidate.LocationId, StringComparer.Ordinal)
                .ThenBy(candidate => candidate.CandidateId, StringComparer.Ordinal)
                .Take(socialCandidateLimit)
                .ToArray();
            if (!string.IsNullOrWhiteSpace(continuationNpc))
            {
                var question = optionId is "social.talk_npc" or "social.gift_npc" &&
                    !string.IsNullOrWhiteSpace(currentLocation) && currentLocation == continuationTarget &&
                    IsOpenCharacterQuestion(snapshot);
                var heldLeg = ReadParameter(boundParameters, SocialCandidateBuilder.HoldLegParameter);
                routed = routed.Select(candidate =>
                {
                    var reasons = candidate.BlockReasons;
                    if (!IsContinuationNpc(candidate)) return candidate;
                    var local = string.Equals(candidate.LocationId, currentLocation, StringComparison.OrdinalIgnoreCase);
                    // A fresh approach to the moving tile could be legal, but would leave the
                    // verified stand. Hold only that same leg, on the existing retry budget.
                    if (candidate.Available && reasons.Length == 0 && !string.IsNullOrEmpty(heldLeg) &&
                        optionId == "social.talk_npc" &&
                        ReadParameter(boundParameters, "continuation.option_id") == optionId &&
                        local && currentLocation == continuationTarget && candidate.Kind == "social_talk_current" &&
                        SocialCandidateBuilder.CurrentLegStand(snapshot, continuationNpc, currentLocation) is
                            { Distance: 0, HasWaitWindow: true } stand && stand.Leg == heldLeg)
                        return SocialContinuationRetryCandidate(snapshot, optionId, candidate, boundParameters);
                    if (candidate.Available || reasons.Length == 0) return candidate;
                    // A same-map exit can clear the gate without the farmer opening
                    // it. Spend one ordinary retry, then require fresh live contact.
                    if (local && currentLocation == continuationTarget &&
                        optionId == "social.talk_npc" && candidate.Kind == "social_talk_current" &&
                        reasons is [SocialCandidateBuilder.FriendshipGateBlock] &&
                        ReadParameter(boundParameters, "continuation.option_id") == optionId &&
                        string.IsNullOrEmpty(heldLeg) &&
                        string.IsNullOrEmpty(ReadParameter(boundParameters, "continuation.retry_count")) &&
                        string.IsNullOrEmpty(ReadParameter(boundParameters, "continuation.retry_game_time")) &&
                        SocialCandidateBuilder.CurrentLegStand(snapshot, continuationNpc, currentLocation, allowDepartureWait: true) is
                            { HasWaitWindow: true })
                        return SocialContinuationRetryCandidate(snapshot, optionId, candidate, boundParameters);
                    if (reasons.Contains("social_menu_must_be_clear"))
                    {
                        var menuOnly = reasons.All(reason => reason == "social_menu_must_be_clear");
                        if (question && local &&
                            reasons.All(reason => reason == "social_menu_must_be_clear" || IsRetryableSocialContinuationBlock(reason)) &&
                            (menuOnly || SocialRetryWindow(snapshot, boundParameters).Block.Length == 0))
                        {
                            // Keep the original blocked row, including gift identity. This is neither
                            // a close command nor a retry: no action has spent the retry budget.
                            candidate.AvailabilityClass = "social_continuation_npc_question";
                            return candidate;
                        }
                        return menuOnly ? SocialContinuationCloseMenu(optionId, candidate) : candidate;
                    }
                    return local && reasons.All(IsRetryableSocialContinuationBlock)
                        ? SocialContinuationRetryCandidate(snapshot, optionId, candidate, boundParameters)
                        : candidate;
                }).ToArray();
            }
            return routed;
        }

        private static bool IsOpenCharacterQuestion(SnapshotEnvelope snapshot) =>
            ReadableStatus(ReadStateFieldStatus(snapshot, "menus", "active_menu")) &&
            ReadStateFieldValue(snapshot, "menus", "active_menu") is { ValueKind: JsonValueKind.Object } menu &&
            ReadString(menu, "type") == "DialogueBox" && ReadBool(menu, "is_open") == true &&
            ReadBool(menu, "event_up") == false && ReadBool(menu, "is_sleep_prompt") == false &&
            ReadBool(menu, "is_tent_sleep_prompt") == false &&
            ReadBool(menu, "dialogue_character_present") == true &&
            !string.IsNullOrWhiteSpace(ReadString(menu, "dialogue_speaker_name")) &&
            ReadBool(menu, "dialogue_is_question") == true &&
            ReadBool(menu, "dialogue_character_is_question") == true &&
            ReadIntOptional(menu, "dialogue_response_count") > 0;

        private static EventCandidate SocialContinuationCloseMenu(string optionId, EventCandidate candidate)
        {
            var npcName = ReadParameter(candidate.Parameters, "npc_name");
            return new EventCandidate
            {
                CandidateId = candidate.CandidateId + ":continuation-close-menu",
                Kind = "recovery_close_menu",
                Available = true,
                LocationId = candidate.LocationId,
                ExpectedEffect = "menu_not_blocking_same_social_objective;fresh_snapshot_replan_required=true",
                EstimatedTicks = 10,
                EnergyCost = 0,
                AvailabilityClass = "social_continuation_menu_recovery",
                GateReasons = candidate.BlockReasons,
                BlockReasons = Array.Empty<string>(),
                Parameters = new[]
                {
                    Parameter("execution_option_id", "executor.close_menu"),
                    Parameter("continuation.option_id", optionId),
                    Parameter("continuation.npc_name", npcName),
                    Parameter("continuation.target_location", candidate.LocationId),
                    Parameter("social_route.position_source", "npcs.social_interaction.current_loaded_instance"),
                    Parameter("social_route.future_schedule_projection", "not_used"),
                    Parameter("social_continuation_dialogue_recovery", "true")
                }
            };
        }

        private static bool IsRetryableSocialContinuationBlock(string reason)
        {
            return reason is "social_no_reachable_adjacent_stand_tile" or
                "social_npc_not_in_player_location" or
                "social_npc_not_in_player_location_stand_skipped" or
                "social_npc_busy" or
                "social_npc_has_controller" or
                "social_npc_sleeping";
        }

        private static (int Count, int? GameTime, string Block) SocialRetryWindow(
            SnapshotEnvelope snapshot, SmallModelActionParameter[] boundParameters)
        {
            var currentGameTime = ReadStateFieldIntOptional(
                snapshot,
                "time",
                "time");
            var retryCount = int.TryParse(
                ReadParameter(boundParameters, "continuation.retry_count"),
                out var parsedRetryCount)
                    ? Math.Max(0, parsedRetryCount)
                    : 0;
            var priorRetryGameTime = int.TryParse(
                ReadParameter(
                    boundParameters,
                    "continuation.retry_game_time"),
                out var parsedRetryGameTime)
                    ? parsedRetryGameTime
                    : (int?)null;
            var retryBlock = currentGameTime is null
                ? "social_continuation_game_time_unavailable"
                : retryCount >= MaxSocialContinuationRetryCount
                    ? "social_continuation_retry_budget_exhausted"
                    : retryCount > 0 &&
                        priorRetryGameTime == currentGameTime
                        ? "social_continuation_game_time_not_advancing"
                        : string.Empty;
            return (retryCount, currentGameTime, retryBlock);
        }

        private static EventCandidate SocialContinuationRetryCandidate(
            SnapshotEnvelope snapshot,
            string optionId,
            EventCandidate candidate,
            SmallModelActionParameter[] boundParameters)
        {
            var npcName = ReadParameter(candidate.Parameters, "npc_name");
            var (retryCount, currentGameTime, retryBlock) = SocialRetryWindow(snapshot, boundParameters);
            var parameters = candidate.Parameters
                .Where(parameter => parameter.Name is not
                    "continuation.option_id" and not
                    "continuation.npc_name" and not
                    "continuation.target_location" and not
                    "continuation.retry_count" and not
                    "continuation.retry_game_time")
                .ToList();
            parameters.AddRange(new[]
            {
                Parameter("continuation.option_id", optionId),
                Parameter("continuation.npc_name", npcName),
                Parameter("continuation.target_location", candidate.LocationId),
                Parameter("social_route.position_source", "npcs.social_interaction.current_loaded_instance"),
                Parameter("social_route.future_schedule_projection", "not_used"),
                Parameter("retry_wait_ticks", SocialContinuationRetryTicks.ToString()),
                Parameter(
                    "continuation.retry_count",
                    (retryCount + 1).ToString()),
                Parameter(
                    "continuation.retry_game_time",
                    currentGameTime?.ToString() ?? string.Empty)
            });

            // The wait step forwards only continuation.*. Preserve the actual gift binding
            // so the next refresh can advance its retry counter without switching stacks.
            if (optionId == "social.gift_npc" && candidate.SlotIndex is int slot &&
                !string.IsNullOrWhiteSpace(candidate.QualifiedItemId))
            {
                parameters.Add(Parameter("continuation.slot_index", slot.ToString()));
                parameters.Add(Parameter("continuation.qualified_item_id", candidate.QualifiedItemId));
            }

            if (!string.IsNullOrWhiteSpace(retryBlock))
            {
                return new EventCandidate
                {
                    CandidateId = candidate.CandidateId +
                        ":continuation-retry-blocked",
                    Kind = "social_continuation_retry_wait",
                    Available = false,
                    LocationId = candidate.LocationId,
                    TileX = candidate.TileX,
                    TileY = candidate.TileY,
                    ExpectedEffect =
                        "same_social_objective_released_for_day=true",
                    EstimatedTicks = 0,
                    EnergyCost = 0,
                    AvailabilityClass =
                        "social_continuation_retry_exhausted",
                    GateReasons = candidate.BlockReasons,
                    BlockReasons = new[] { retryBlock },
                    Parameters = parameters.ToArray()
                };
            }

            return new EventCandidate
            {
                CandidateId = candidate.CandidateId + ":continuation-retry-wait",
                Kind = "social_continuation_retry_wait",
                Available = true,
                LocationId = candidate.LocationId,
                TileX = candidate.TileX,
                TileY = candidate.TileY,
                ExpectedEffect = "same_social_objective_retained=true;fresh_snapshot_replan_required=true;future_schedule_projection_not_used=true",
                EstimatedTicks = SocialContinuationRetryTicks,
                EnergyCost = 0,
                AvailabilityClass = "current_loaded_social_target_temporarily_unreachable_retry",
                GateReasons = candidate.BlockReasons,
                BlockReasons = Array.Empty<string>(),
                Parameters = parameters.ToArray()
            };
        }

        private static EventCandidate LastObservedSocialContinuationCandidate(
            string optionId,
            string npcName,
            string targetLocation,
            SmallModelActionParameter[] boundParameters)
        {
            var parameters = new List<SmallModelActionParameter>
            {
                Parameter("npc_name", npcName),
                Parameter("social_route.position_source", "continuation.last_observed_current_loaded_instance")
            };
            foreach (var name in new[]
            {
                "continuation.slot_index",
                "continuation.qualified_item_id",
                "continuation.partnership_action_kind",
                "continuation.observed_state_hash",
                "continuation.observed_game_time",
                "continuation.retry_count",
                "continuation.retry_game_time"
            })
            {
                var value = ReadParameter(boundParameters, name);
                if (!string.IsNullOrWhiteSpace(value)) parameters.Add(Parameter(name, value));
            }

            return new EventCandidate
            {
                CandidateId = "social:continuation:" + optionId + ":" + npcName,
                Kind = optionId == "social.gift_npc"
                    ? "social_gift_current"
                    : optionId == "social.advance_partnership"
                        ? PartnershipContinuationCandidateKind(ReadParameter(boundParameters, "continuation.partnership_action_kind"))
                        : "social_talk_current",
                Available = false,
                LocationId = targetLocation,
                ExpectedEffect = "social_target_from_last_observed_loaded_instance=true;fresh_snapshot_required_after_each_connector=true",
                AvailabilityClass = "last_observed_social_target_route_only",
                BlockReasons = new[] { "social_npc_not_in_player_location" },
                Parameters = parameters.ToArray()
            };
        }

        private static Func<string, (ResolvedRoutePlan? Plan, bool DateBlocked)> SocialRouteLookup(
            SnapshotEnvelope snapshot, string currentLocation, EventCandidate[] routeCandidates)
        {
            var routes = new Dictionary<string, (ResolvedRoutePlan? Plan, bool DateBlocked)>(StringComparer.OrdinalIgnoreCase);
            var towerLocked = LegacyTowerEntranceLocked(snapshot);
            var statueBlocking = RailroadStatueBlocking(snapshot);
            bool Include(JsonElement edge) => IncludeSocialRouteEdge(edge, towerLocked, statueBlocking);
            return location =>
            {
                if (!routes.TryGetValue(location, out var route))
                {
                    var plan = FindResolvedRoutePlans(snapshot, currentLocation, location, routeCandidates,
                        Include, ConnectorRouteExecutionBudgetPolicy.SocialFollowupMinutes).FirstOrDefault();
                    route = (plan, plan is null &&
                        FindResolvedRoutePlan(snapshot, currentLocation, location, routeCandidates) is not null);
                    routes.Add(location, route);
                }
                return route;
            };
        }

        // Older gates only described LockedDoorWarp. The lifecycle separates the
        // acting player's letter from the host's membership and six room mails.
        private static bool LegacyTowerEntranceLocked(SnapshotEnvelope snapshot) =>
            TryReadStrictStateFieldValue(snapshot, "world_progress", "community_center", out var center) &&
            ReadBool(center, "joja_membership_received") == false &&
            center.TryGetProperty("lifecycle", out var lifecycle) &&
            lifecycle.ValueKind == JsonValueKind.Object &&
            ReadString(lifecycle, "projection_status") == "complete_locked_base_1.6.15" &&
            ReadBool(lifecycle, "wizard_letter_received") == false &&
            ReadBool(lifecycle, "all_area_completion_mails_received") == false;

        // A resolved map warp beyond the statue is not an accessible back entrance.
        private static bool RailroadStatueBlocking(SnapshotEnvelope snapshot) =>
            TryReadStrictStateFieldValue(snapshot, "locations", "dark_talisman_access", out var access) &&
            access.ValueKind == JsonValueKind.Object &&
            ReadString(access, "projection_status") == "complete_locked_base_1.6.15_native_contract" &&
            access.TryGetProperty("railroad_statue", out var statue) &&
            ReadBool(statue, "location_loaded") == true && ReadBool(statue, "identity_exact") == true &&
            ReadBool(statue, "gone") == false;

        private static bool IncludeSocialRouteEdge(JsonElement edge, bool towerLocked, bool statueBlocking)
        {
            if (statueBlocking && ReadString(edge, "from_location") == "Railroad" &&
                ReadString(edge, "target_location") == "WitchWarpCave" && ReadString(edge, "kind") == "warp")
                return false;
            if (!edge.TryGetProperty("gate", out var gate) || gate.ValueKind != JsonValueKind.Object)
                return true;
            if (ReadBool(gate, "wizard_house_locked") ?? (towerLocked &&
                ReadString(edge, "from_location") == "Forest" && ReadString(edge, "target_location") == "WizardHouse" &&
                ReadString(edge, "kind") == "locked_door_warp" && ReadString(edge, "source_property") == "Buildings.Action"))
                return false;
            return !string.IsNullOrWhiteSpace(ReadString(gate, "unresolved_reason")) ||
                ReadBool(gate, "allowed_now") == true || ReadBool(gate, "allowed_on_capture_date") != false;
        }

        private static EventCandidate SocialRouteCandidate(
            SnapshotEnvelope snapshot,
            string optionId,
            EventCandidate socialCandidate,
            string currentLocation,
            (ResolvedRoutePlan? Plan, bool DateBlocked) route)
        {
            var remainingReasons = socialCandidate.BlockReasons
                .Where(reason => reason != "social_npc_not_in_player_location" &&
                    reason != "social_npc_not_in_player_location_stand_skipped" &&
                    reason != "partnership_npc_not_in_player_location")
                .ToList();
            var routePlan = route.Plan;
            if (routePlan is null)
            {
                remainingReasons.Add(route.DateBlocked
                    ? "social_cross_map_route_gate_unavailable_on_capture_date"
                    : "social_cross_map_route_unavailable");
                var blocked = CopySocialRouteCandidate(
                    socialCandidate,
                    optionId,
                    currentLocation,
                    null,
                    0,
                    remainingReasons);
                if (route.DateBlocked)
                {
                    blocked.AllowedNow = false;
                    blocked.AllowedToday = false;
                }
                return blocked;
            }

            var routeCandidate = routePlan.FirstActionCandidate;
            if (routeCandidate is null)
            {
                remainingReasons.Add("social_cross_map_first_connector_not_available");
            }
            else
            {
                remainingReasons.AddRange(routeCandidate.BlockReasons);
                if (remainingReasons.Count == 0 && routePlan.Path.Length == 1 &&
                    ReadParameter(routeCandidate.Parameters, "expected_target_location") == socialCandidate.LocationId &&
                    int.TryParse(ReadParameter(routeCandidate.Parameters, "expected_arrival_tile_x"), out var x) &&
                    int.TryParse(ReadParameter(routeCandidate.Parameters, "expected_arrival_tile_y"), out var y) &&
                    ClosedDoorBeforeContact(snapshot, socialCandidate.LocationId,
                        ReadParameter(socialCandidate.Parameters, "npc_name"), x, y))
                    remainingReasons.Add(SocialCandidateBuilder.FriendshipGateBlock);
            }

            return CopySocialRouteCandidate(
                socialCandidate,
                optionId,
                currentLocation,
                routeCandidate,
                routePlan.Path.Length,
                remainingReasons);
        }

        private static string PartnershipContinuationCandidateKind(string actionKind)
        {
            return actionKind switch
            {
                "bouquet" => "partnership_bouquet_current",
                "propose_marriage" => "partnership_propose_marriage_current",
                "propose_roommate" => "partnership_propose_roommate_current",
                _ => string.Empty
            };
        }

        private static EventCandidate CopySocialRouteCandidate(
            EventCandidate socialCandidate,
            string optionId,
            string currentLocation,
            EventCandidate? routeCandidate,
            int remainingConnectorCount,
            IEnumerable<string> blockReasons)
        {
            var npcName = ReadParameter(socialCandidate.Parameters, "npc_name");
            var reasons = blockReasons
                .Where(reason => !string.IsNullOrWhiteSpace(reason))
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            var routeParameters = routeCandidate?.Parameters ?? Array.Empty<SmallModelActionParameter>();
            var continuationParameters = new List<SmallModelActionParameter>
            {
                Parameter("continuation.option_id", optionId),
                Parameter("continuation.npc_name", npcName),
                Parameter("continuation.target_location", socialCandidate.LocationId),
                Parameter("social_route.remaining_connector_count", remainingConnectorCount.ToString()),
                Parameter("social_route.position_source", string.IsNullOrWhiteSpace(ReadParameter(socialCandidate.Parameters, "social_route.position_source"))
                    ? "npcs.social_interaction.current_loaded_instance"
                    : ReadParameter(socialCandidate.Parameters, "social_route.position_source")),
                Parameter("social_route.future_schedule_projection", "not_used")
            };
            var slotIndex = ReadParameter(socialCandidate.Parameters, "slot_index");
            var qualifiedItemId = ReadParameter(socialCandidate.Parameters, "qualified_item_id");
            var partnershipActionKind = ReadParameter(socialCandidate.Parameters, "partnership_action_kind");
            if (!string.IsNullOrWhiteSpace(slotIndex))
            {
                continuationParameters.Add(Parameter("continuation.slot_index", slotIndex));
            }
            if (!string.IsNullOrWhiteSpace(qualifiedItemId))
            {
                continuationParameters.Add(Parameter("continuation.qualified_item_id", qualifiedItemId));
            }
            if (!string.IsNullOrWhiteSpace(partnershipActionKind))
            {
                continuationParameters.Add(Parameter("continuation.partnership_action_kind", partnershipActionKind));
            }

            var expectedTargetLocation = ReadParameter(routeParameters, "expected_target_location");
            return new EventCandidate
            {
                CandidateId = socialCandidate.CandidateId + ":route:" + currentLocation + ":" +
                    (routeCandidate?.TileX?.ToString() ?? "none") + "," +
                    (routeCandidate?.TileY?.ToString() ?? "none"),
                Kind = "route_connector_tile",
                Available = routeCandidate is not null && reasons.Length == 0,
                LocationId = currentLocation,
                TileX = routeCandidate?.TileX,
                TileY = routeCandidate?.TileY,
                ExpectedEffect = "social_route_target_npc=" + npcName +
                    ";social_target_location=" + socialCandidate.LocationId +
                    ";next_location=" + expectedTargetLocation +
                    ";one_connector_then_fresh_snapshot=true" +
                    ";future_schedule_projection_not_used=true",
                ItemId = socialCandidate.ItemId,
                QualifiedItemId = socialCandidate.QualifiedItemId,
                SlotIndex = socialCandidate.SlotIndex,
                Quantity = socialCandidate.Quantity,
                EstimatedTicks = routeCandidate?.EstimatedTicks ?? -1,
                EnergyCost = 0,
                AvailabilityClass = routeCandidate is not null && reasons.Length == 0
                    ? "current_loaded_npc_cross_map_route_step"
                    : routeCandidate?.AllowedToday == true
                        ? "current_loaded_npc_cross_map_route_deferred"
                        : "current_loaded_npc_cross_map_route_blocked",
                AllowedNow = routeCandidate?.AllowedNow,
                AllowedToday = routeCandidate?.AllowedToday,
                NextOpenTime = routeCandidate?.NextOpenTime,
                EffectiveOpenTime = routeCandidate?.EffectiveOpenTime,
                ClosesAt = routeCandidate?.ClosesAt,
                WaitCost = routeCandidate?.WaitCost,
                GateReasons = routeCandidate?.GateReasons ?? Array.Empty<string>(),
                BlockReasons = reasons,
                Parameters = socialCandidate.Parameters
                    .Concat(routeParameters)
                    .Concat(continuationParameters)
                    .ToArray()
            };
        }

    }
}
