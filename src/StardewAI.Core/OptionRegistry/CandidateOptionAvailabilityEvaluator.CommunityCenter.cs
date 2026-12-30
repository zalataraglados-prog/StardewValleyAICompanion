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
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.OptionRegistry;

public sealed partial class CandidateOptionAvailabilityEvaluator
{
    private EventCandidate[] CommunityCenterDonationCandidates(SnapshotEnvelope snapshot, StrategyCommitmentLedger? ledger)
    {
        var progress = ReadStateFieldValue(snapshot, "world_progress", "community_center");
        if (!progress.HasValue || progress.Value.ValueKind != JsonValueKind.Object ||
            !progress.Value.TryGetProperty("bundle_rows", out var bundles) || bundles.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<EventCandidate>();
        }

        var progressRow = progress.Value;
        var routeState = ReadString(progressRow, "route_state");
        var canReadJunimoText = ReadBool(progressRow, "can_read_junimo_text") == true;
        var rowCountExact = ReadInt(progressRow, "bundle_data_row_count") == ReadInt(progressRow, "projected_bundle_row_count") &&
            ReadInt(progressRow, "unavailable_bundle_row_count") == 0;
        var currentLocation = ReadStateFieldString(snapshot, "player", "location_id");
        if (CommunityCenterOpening(snapshot, progressRow, currentLocation, routeState) is { } opening)
            return [opening];
        var remoteNotes = rowCountExact && ReadBool(progressRow, "community_center_is_current_location") == false
            ? RemoteCommunityCenterNotes(progressRow, bundles)
            : null;
        var firstNoteCandidates = CommunityCenterFirstNoteCandidates(
            snapshot,
            progressRow,
            bundles,
            currentLocation,
            routeState,
            rowCountExact,
            remoteNotes?.GetValueOrDefault(1));
        if (firstNoteCandidates.Length > 0)
        {
            return firstNoteCandidates;
        }
        var rewardCandidates = CommunityCenterRewardCandidates(
            snapshot,
            progressRow,
            bundles,
            currentLocation,
            routeState,
            canReadJunimoText,
            rowCountExact);
        if (rewardCandidates.Any(candidate => candidate.Available))
        {
            return rewardCandidates;
        }
        var moneyPaymentCandidates = CommunityCenterMoneyPaymentCandidates(
            snapshot,
            progressRow,
            bundles,
            currentLocation,
            routeState,
            canReadJunimoText,
            rowCountExact,
            remoteNotes?.GetValueOrDefault(4));
        if (ReadBool(progressRow, "community_center_is_current_location") != true)
        {
            return rewardCandidates
                .Concat(moneyPaymentCandidates)
                .Concat(CommunityCenterDonationRouteCandidates(
                    snapshot,
                    ledger,
                    progressRow,
                    bundles,
                    currentLocation,
                    routeState,
                    canReadJunimoText,
                    rowCountExact,
                    remoteNotes))
                .ToArray();
        }

        var playerX = ReadStateFieldInt(snapshot, "player", "tile_x");
        var playerY = ReadStateFieldInt(snapshot, "player", "tile_y");
        var result = new List<EventCandidate>(rewardCandidates);
        result.AddRange(moneyPaymentCandidates);

        foreach (var bundle in bundles.EnumerateArray().Where(row => row.ValueKind == JsonValueKind.Object))
        {
            if (!bundle.TryGetProperty("donation_candidates", out var candidates) || candidates.ValueKind != JsonValueKind.Array)
            {
                continue;
            }
            var noteX = NullableReadInt(bundle, "note_tile_x");
            var noteY = NullableReadInt(bundle, "note_tile_y");
            var interactionX = NullableReadInt(bundle, "interaction_tile_x");
            var interactionY = NullableReadInt(bundle, "interaction_tile_y");
            var stand = interactionX.HasValue && interactionY.HasValue ? FindBestStandTile(snapshot, interactionX.Value, interactionY.Value) : null;
            foreach (var candidate in candidates.EnumerateArray().Where(row => row.ValueKind == JsonValueKind.Object))
            {
                var reasons = new List<string>();
                var actionStatus = ReadString(candidate, "action_status");
                if (actionStatus != "ready")
                {
                    reasons.Add(string.IsNullOrWhiteSpace(actionStatus) ? "community_center_donation_projection_unavailable" : actionStatus);
                }
                if (routeState != "undecided" && routeState != "community_center_locked")
                {
                    reasons.Add(routeState == "conflicting_irreversible_flags"
                        ? "community_center_route_state_conflict"
                        : "community_center_route_locked_out_by_joja");
                }
                if (!rowCountExact)
                {
                    reasons.Add("community_center_bundle_projection_incomplete");
                }
                if (!canReadJunimoText)
                {
                    reasons.Add("community_center_junimo_text_not_readable");
                }
                if (ReadString(bundle, "projection_status") != "exact")
                {
                    reasons.Add("community_center_bundle_row_unavailable");
                }
                if (!noteX.HasValue || !noteY.HasValue)
                {
                    reasons.Add("community_center_note_tile_unavailable");
                }
                if (!interactionX.HasValue || !interactionY.HasValue)
                {
                    reasons.Add("community_center_interaction_tile_unavailable");
                }
                if (stand is null)
                {
                    reasons.Add("community_center_note_no_reachable_stand_tile");
                }

                var slot = ReadInt(candidate, "inventory_slot_index");
                if (!DonationSlotAvailable(snapshot, ledger, candidate))
                    reasons.Add("donation_material_reserved_or_drifted");
                var ingredientIndex = ReadInt(candidate, "ingredient_index");
                var before = ReadInt(candidate, "completed_ingredient_count_before");
                var after = ReadInt(candidate, "completed_ingredient_count_after");
                var requiredSlots = ReadInt(bundle, "required_slot_count");
                var ingredientCount = bundle.TryGetProperty("ingredients", out var ingredients) && ingredients.ValueKind == JsonValueKind.Array
                    ? ingredients.GetArrayLength()
                    : 0;
                var completesBundle = ReadBool(candidate, "completes_bundle") == true;
                var expectedAfter = completesBundle ? ingredientCount : before + 1;
                if (!CommunityCenterDonationProjectionIsValid(
                        progressRow,
                        bundle,
                        candidate,
                        slot,
                        ingredientIndex,
                        requiredSlots,
                        ingredientCount,
                        after,
                        expectedAfter,
                        completesBundle))
                {
                    reasons.Add("community_center_donation_candidate_typed_projection_invalid");
                }
                var parameters = stand is null || !noteX.HasValue || !noteY.HasValue || !interactionX.HasValue || !interactionY.HasValue
                    ? Array.Empty<SmallModelActionParameter>()
                    : CommunityCenterDonationParameters(progressRow, bundle, candidate, stand.X, stand.Y, noteX.Value, noteY.Value, interactionX.Value, interactionY.Value);
                var distance = stand is null ? 0 : Math.Abs(playerX - stand.X) + Math.Abs(playerY - stand.Y);

                result.Add(new EventCandidate
                {
                    CandidateId = "community-center-donate:" + ReadInt(bundle, "bundle_id") + ":" + ingredientIndex + ":" + slot,
                    Kind = "donate_community_center_item",
                    Available = reasons.Count == 0,
                    LocationId = "CommunityCenter",
                    TileX = interactionX,
                    TileY = interactionY,
                    ExpectedEffect = CommunityCenterDonationExpectedEffect(bundle, candidate),
                    ItemId = ReadString(candidate, "item_id"),
                    QualifiedItemId = ReadString(candidate, "qualified_item_id"),
                    SlotIndex = slot,
                    Quantity = ReadInt(candidate, "required_stack"),
                    EstimatedTicks = Math.Max(300, distance * 60 + 300),
                    AvailabilityClass = "transparent_native_community_center_donation",
                    AllowedNow = reasons.Count == 0,
                    BlockReasons = reasons.Distinct(StringComparer.Ordinal).ToArray(),
                    Parameters = parameters
                });
            }
        }
        return result.ToArray();
    }

    private EventCandidate[] CommunityCenterFirstNoteCandidates(
        SnapshotEnvelope snapshot,
        JsonElement progress,
        JsonElement bundles,
        string currentLocation,
        string routeState,
        bool rowCountExact,
        bool? remoteNote)
    {
        if (!progress.TryGetProperty("lifecycle", out var lifecycle) ||
            lifecycle.ValueKind != JsonValueKind.Object ||
            ReadString(lifecycle, "stage") != "first_junimo_note_pending" ||
            ReadBool(lifecycle, "first_junimo_note_seen") == true)
        {
            return Array.Empty<EventCandidate>();
        }

        var craftsRoom = bundles.EnumerateArray()
            .Where(row => row.ValueKind == JsonValueKind.Object)
            .Where(row => ReadInt(row, "area_id") == 1)
            .OrderBy(row => ReadInt(row, "bundle_id"))
            .FirstOrDefault();
        if (craftsRoom.ValueKind != JsonValueKind.Object)
        {
            return Array.Empty<EventCandidate>();
        }

        if (ReadBool(progress, "community_center_is_current_location") != true)
        {
            var route = FindResolvedRoutePlan(
                snapshot,
                currentLocation,
                "CommunityCenter",
                RouteConnectorCandidates(snapshot, int.MaxValue)
                    .Where(candidate => candidate.Kind == "route_connector_tile")
                    .ToArray());
            var connector = route?.FirstActionCandidate;
            var reasons = CommunityCenterFirstNoteBlockReasons(
                lifecycle,
                craftsRoom,
                routeState,
                rowCountExact,
                requireReachableStand: false,
                standAvailable: true,
                remoteNote: remoteNote);
            reasons.AddRange(connector?.BlockReasons ??
                new[] { "community_center_first_note_cross_map_route_unavailable" });
            var distinct = reasons.Distinct(StringComparer.Ordinal).ToArray();
            return new[]
            {
                new EventCandidate
                {
                    CandidateId = "community-center-first-note-route:" + currentLocation,
                    Kind = "route_connector_tile",
                    Available = connector is not null && connector.Available && distinct.Length == 0,
                    LocationId = currentLocation,
                    TileX = connector?.TileX,
                    TileY = connector?.TileY,
                    ExpectedEffect = (connector?.ExpectedEffect ?? string.Empty) +
                        ";community_center_lifecycle=first_junimo_note_pending;one_connector_then_fresh_snapshot=true",
                    EstimatedTicks = connector?.EstimatedTicks ?? -1,
                    EnergyCost = connector?.EnergyCost ?? 0,
                    AvailabilityClass = connector is null
                        ? "community_center_first_note_route_blocked"
                        : "community_center_first_note_rolling_route",
                    AllowedNow = connector?.AllowedNow,
                    AllowedToday = connector?.AllowedToday,
                    NextOpenTime = connector?.NextOpenTime,
                    EffectiveOpenTime = connector?.EffectiveOpenTime,
                    ClosesAt = connector?.ClosesAt,
                    WaitCost = connector?.WaitCost,
                    GateReasons = connector?.GateReasons ?? Array.Empty<string>(),
                    BlockReasons = distinct,
                    Parameters = (connector?.Parameters ?? Array.Empty<SmallModelActionParameter>())
                        .Concat(new[]
                        {
                            Parameter("continuation.option_id", "community_center.donate_bundle_items"),
                            Parameter("continuation.target_location", "CommunityCenter"),
                            Parameter("continuation.lifecycle_stage", "first_junimo_note_pending")
                        })
                        .ToArray()
                }
            };
        }

        var noteX = NullableReadInt(craftsRoom, "note_tile_x");
        var noteY = NullableReadInt(craftsRoom, "note_tile_y");
        var interactionX = NullableReadInt(craftsRoom, "interaction_tile_x");
        var interactionY = NullableReadInt(craftsRoom, "interaction_tile_y");
        var stand = interactionX.HasValue && interactionY.HasValue
            ? FindBestStandTile(snapshot, interactionX.Value, interactionY.Value)
            : null;
        var blockReasons = CommunityCenterFirstNoteBlockReasons(
            lifecycle,
            craftsRoom,
            routeState,
            rowCountExact,
            requireReachableStand: true,
            standAvailable: stand is not null);
        if (!noteX.HasValue || !noteY.HasValue ||
            !interactionX.HasValue || !interactionY.HasValue)
        {
            blockReasons.Add("community_center_first_note_endpoint_unavailable");
        }

        var playerX = ReadStateFieldInt(snapshot, "player", "tile_x");
        var playerY = ReadStateFieldInt(snapshot, "player", "tile_y");
        var distance = stand is null
            ? 0
            : Math.Abs(playerX - stand.X) + Math.Abs(playerY - stand.Y);
        var parameters = stand is null || !noteX.HasValue || !noteY.HasValue ||
            !interactionX.HasValue || !interactionY.HasValue
                ? Array.Empty<SmallModelActionParameter>()
                : new[]
                {
                    Parameter("target_location", "CommunityCenter"),
                    Parameter("stand_tile_x", stand.X.ToString(CultureInfo.InvariantCulture)),
                    Parameter("stand_tile_y", stand.Y.ToString(CultureInfo.InvariantCulture)),
                    Parameter("community_center_note_tile_x", noteX.Value.ToString(CultureInfo.InvariantCulture)),
                    Parameter("community_center_note_tile_y", noteY.Value.ToString(CultureInfo.InvariantCulture)),
                    Parameter("bundle_area_id", "1"),
                    Parameter("bundle_area_name", ReadString(craftsRoom, "area_name")),
                    Parameter("route_state", routeState),
                    Parameter("interaction_kind", "community_center_note"),
                    Parameter("expected_action_type", "CommunityCenterBundleNote"),
                    Parameter("native_contract", "CommunityCenter.checkAction_then_JunimoNoteMenu.setUpMenu"),
                    Parameter("max_movement_tiles", "512")
                };
        var distinctBlocks = blockReasons.Distinct(StringComparer.Ordinal).ToArray();
        return new[]
        {
            new EventCandidate
            {
                CandidateId = "community-center-read-first-note:area=1",
                Kind = "read_first_junimo_note",
                Available = distinctBlocks.Length == 0,
                LocationId = "CommunityCenter",
                TileX = interactionX,
                TileY = interactionY,
                ExpectedEffect = "world_progress.community_center.lifecycle.first_junimo_note_seen=true;wizardJunimoNote=received_or_pending;menus.active_menu.type=JunimoNoteMenu",
                EstimatedTicks = Math.Max(90, distance * 60 + 30),
                EnergyCost = 0,
                AvailabilityClass = "transparent_native_community_center_first_note",
                AllowedNow = distinctBlocks.Length == 0,
                BlockReasons = distinctBlocks,
                Parameters = parameters
            }
        };
    }

    private static List<string> CommunityCenterFirstNoteBlockReasons(
        JsonElement lifecycle,
        JsonElement craftsRoom,
        string routeState,
        bool rowCountExact,
        bool requireReachableStand,
        bool standAvailable,
        bool? remoteNote = null)
    {
        var reasons = new List<string>();
        if (ReadString(lifecycle, "projection_status") != "complete_locked_base_1.6.15")
            reasons.Add("community_center_lifecycle_asset_lock_missing");
        if (ReadBool(lifecycle, "door_unlock_received") != true)
            reasons.Add("community_center_door_unlock_not_received");
        if (routeState is not ("undecided" or "community_center_locked"))
            reasons.Add("community_center_route_locked_out_by_joja");
        if (!rowCountExact)
            reasons.Add("community_center_bundle_projection_incomplete");
        if (ReadString(craftsRoom, "projection_status") != "exact" ||
            (remoteNote ?? ReadBool(craftsRoom, "note_appears")) != true ||
            ReadBool(craftsRoom, "area_mutex_locked") == true)
        {
            reasons.Add("community_center_first_note_projection_not_ready");
        }
        if (requireReachableStand && !standAvailable)
            reasons.Add("community_center_first_note_no_reachable_stand_tile");
        return reasons;
    }

    private static bool DonationSlotAvailable(SnapshotEnvelope snapshot, StrategyCommitmentLedger? ledger, JsonElement row) =>
        DonationMaterialSupply.Allows(snapshot, ledger, NullableReadInt(row, "inventory_slot_index"),
            ReadString(row, "qualified_item_id"), NullableReadInt(row, "stack_before"),
            NullableReadInt(row, "required_stack"), NullableReadInt(row, "quality"));

    private EventCandidate[] CommunityCenterDonationRouteCandidates(
        SnapshotEnvelope snapshot,
        StrategyCommitmentLedger? ledger,
        JsonElement progress,
        JsonElement bundles,
        string currentLocation,
        string routeState,
        bool canReadJunimoText,
        bool rowCountExact,
        IReadOnlyDictionary<int, bool?>? remoteNotes)
    {
        var route = FindResolvedRoutePlan(
            snapshot,
            currentLocation,
            "CommunityCenter",
            RouteConnectorCandidates(snapshot, int.MaxValue)
                .Where(candidate => candidate.Kind == "route_connector_tile")
                .ToArray());
        var connector = route?.FirstActionCandidate;
        var result = new List<EventCandidate>();
        foreach (var bundle in bundles.EnumerateArray()
                     .Where(row => row.ValueKind == JsonValueKind.Object))
        {
            if (!bundle.TryGetProperty("donation_candidates", out var candidates) ||
                candidates.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var candidate in candidates.EnumerateArray()
                         .Where(row => row.ValueKind == JsonValueKind.Object))
            {
                var reasons = new List<string>();
                var noteLocked = remoteNotes?.GetValueOrDefault(ReadInt(bundle, "area_id")) == false;
                if (noteLocked)
                    reasons.Add("community_center_area_note_locked");
                if (ReadString(candidate, "action_status") !=
                    "community_center_not_current_location")
                {
                    reasons.Add("community_center_remote_donation_projection_unavailable");
                }
                if (routeState is not ("undecided" or "community_center_locked"))
                {
                    reasons.Add(routeState == "conflicting_irreversible_flags"
                        ? "community_center_route_state_conflict"
                        : "community_center_route_locked_out_by_joja");
                }
                if (!rowCountExact)
                {
                    reasons.Add("community_center_bundle_projection_incomplete");
                }
                if (!canReadJunimoText)
                {
                    reasons.Add("community_center_junimo_text_not_readable");
                }
                if (ReadString(bundle, "projection_status") != "exact" ||
                    !NullableReadInt(bundle, "note_tile_x").HasValue ||
                    !NullableReadInt(bundle, "note_tile_y").HasValue ||
                    !NullableReadInt(bundle, "interaction_tile_x").HasValue ||
                    !NullableReadInt(bundle, "interaction_tile_y").HasValue)
                {
                    reasons.Add("community_center_bundle_endpoint_unavailable");
                }

                var slot = ReadInt(candidate, "inventory_slot_index");
                var slotAvailable = DonationSlotAvailable(snapshot, ledger, candidate);
                if (!slotAvailable)
                    reasons.Add("donation_material_reserved_or_drifted");
                var ingredientIndex = ReadInt(candidate, "ingredient_index");
                var requiredSlots = ReadInt(bundle, "required_slot_count");
                var ingredientCount = bundle.TryGetProperty("ingredients", out var ingredients) &&
                    ingredients.ValueKind == JsonValueKind.Array
                        ? ingredients.GetArrayLength()
                        : 0;
                var completesBundle = ReadBool(candidate, "completes_bundle") == true;
                var after = ReadInt(candidate, "completed_ingredient_count_after");
                var expectedAfter = completesBundle
                    ? ingredientCount
                    : ReadInt(candidate, "completed_ingredient_count_before") + 1;
                if (!CommunityCenterDonationProjectionIsValid(
                        progress,
                        bundle,
                        candidate,
                        slot,
                        ingredientIndex,
                        requiredSlots,
                        ingredientCount,
                        after,
                        expectedAfter,
                        completesBundle))
                {
                    reasons.Add("community_center_donation_candidate_typed_projection_invalid");
                }
                reasons.AddRange(connector?.BlockReasons ??
                    new[] { "community_center_cross_map_route_unavailable" });

                var qualifiedItemId = ReadString(candidate, "qualified_item_id");
                var continuation = new[]
                {
                    Parameter("continuation.option_id", "community_center.donate_bundle_items"),
                    Parameter("continuation.target_location", "CommunityCenter"),
                    Parameter(
                        "continuation." +
                        CommunityCenterDonationParameterProtocol.BundleDataKey,
                        ReadString(bundle, "bundle_data_key")),
                    Parameter("continuation.bundle_id", ReadInt(bundle, "bundle_id").ToString(CultureInfo.InvariantCulture)),
                    Parameter(
                        "continuation." +
                        CommunityCenterDonationParameterProtocol.BundleIngredientIndex,
                        ingredientIndex.ToString(CultureInfo.InvariantCulture)),
                    Parameter("continuation.inventory_slot_index", slot.ToString(CultureInfo.InvariantCulture)),
                    Parameter("continuation.expected_stack_before", ReadInt(candidate, "stack_before").ToString(CultureInfo.InvariantCulture)),
                    Parameter("continuation.item_id", ReadString(candidate, "item_id")),
                    Parameter(
                        "continuation." +
                        CommunityCenterDonationParameterProtocol.QualifiedItemId,
                        qualifiedItemId),
                    Parameter("continuation.expected_item_quality", ReadInt(candidate, "quality").ToString(CultureInfo.InvariantCulture)),
                    Parameter(
                        "continuation." +
                        CommunityCenterDonationParameterProtocol.RequiredStack,
                        ReadInt(candidate, "required_stack").ToString(
                            CultureInfo.InvariantCulture))
                };
                var distinctReasons = reasons.Distinct(StringComparer.Ordinal).ToArray();
                result.Add(new EventCandidate
                {
                    CandidateId = "community-center-donate-route:" +
                        ReadInt(bundle, "bundle_id") + ":" + ingredientIndex + ":" + slot + ":" + currentLocation,
                    Kind = "route_connector_tile",
                    Available = connector is not null && connector.Available && distinctReasons.Length == 0,
                    LocationId = currentLocation,
                    TileX = connector?.TileX,
                    TileY = connector?.TileY,
                    ExpectedEffect = (connector?.ExpectedEffect ?? string.Empty) +
                        ";community_center_target_bundle=" + ReadInt(bundle, "bundle_id") +
                        ";community_center_target_item=" + qualifiedItemId +
                        ";one_connector_then_fresh_snapshot=true",
                    ItemId = ReadString(candidate, "item_id"),
                    QualifiedItemId = qualifiedItemId,
                    SlotIndex = slot,
                    Quantity = ReadInt(candidate, "required_stack"),
                    EstimatedTicks = connector?.EstimatedTicks ?? -1,
                    EnergyCost = connector?.EnergyCost ?? 0,
                    AvailabilityClass = connector is null
                        ? "community_center_donation_route_blocked"
                        : "community_center_donation_rolling_route",
                    AllowedNow = noteLocked || !slotAvailable ? false : connector?.AllowedNow,
                    AllowedToday = connector?.AllowedToday,
                    NextOpenTime = connector?.NextOpenTime,
                    EffectiveOpenTime = connector?.EffectiveOpenTime,
                    ClosesAt = connector?.ClosesAt,
                    WaitCost = connector?.WaitCost,
                    GateReasons = connector?.GateReasons ?? Array.Empty<string>(),
                    BlockReasons = distinctReasons,
                    Parameters = (connector?.Parameters ?? Array.Empty<SmallModelActionParameter>())
                        .Concat(continuation)
                        .ToArray()
                });
            }
        }
        return result.ToArray();
    }

    internal static bool CommunityCenterDonationProjectionIsValid(
        JsonElement progress,
        JsonElement bundle,
        JsonElement candidate,
        int slot,
        int ingredientIndex,
        int requiredSlots,
        int ingredientCount,
        int after,
        int expectedAfter,
        bool completesBundle) =>
        slot >= 0 &&
        ingredientIndex >= 0 &&
        requiredSlots >= 1 &&
        ingredientCount >= requiredSlots &&
        after == expectedAfter &&
        ReadInt(candidate, "required_stack") >= 1 &&
        ReadInt(candidate, "stack_after") ==
            ReadInt(candidate, "stack_before") - ReadInt(candidate, "required_stack") &&
        ReadInt(candidate, "inventory_item_total_before") >= ReadInt(candidate, "stack_before") &&
        ReadInt(candidate, "inventory_item_total_after") ==
            ReadInt(candidate, "inventory_item_total_before") - ReadInt(candidate, "required_stack") &&
        ReadBool(candidate, "expected_bundle_reward_available_after") ==
            (ReadBool(bundle, "reward_available") == true || completesBundle) &&
        ReadInt(candidate, "expected_complete_bundle_count_after") >=
            ReadInt(progress, "complete_bundle_count") &&
        ReadBool(candidate, "completes_area") ==
            (ReadBool(bundle, "area_complete") != true &&
             ReadBool(candidate, "expected_area_complete_after") == true) &&
        ReadBool(candidate, "expected_area_completion_mail_pending_after") ==
            (ReadBool(bundle, "area_completion_mail_pending") == true ||
             ReadBool(candidate, "completes_area") == true) &&
        ReadBool(candidate, "expected_bulletin_thank_you_pending_after") ==
            (ReadBool(bundle, "bulletin_thank_you_pending") == true ||
             ReadBool(candidate, "completes_area") == true && ReadInt(bundle, "area_id") == 5);

    private static SmallModelActionParameter[] CommunityCenterDonationParameters(
        JsonElement progress,
        JsonElement bundle,
        JsonElement candidate,
        int standX,
        int standY,
        int noteX,
        int noteY,
        int interactionX,
        int interactionY)
    {
        return new[]
        {
            Parameter("target_location", "CommunityCenter"),
            Parameter("stand_tile_x", standX.ToString()),
            Parameter("stand_tile_y", standY.ToString()),
            Parameter("community_center_note_tile_x", noteX.ToString()),
            Parameter("community_center_note_tile_y", noteY.ToString()),
            Parameter("interaction_tile_x", interactionX.ToString()),
            Parameter("interaction_tile_y", interactionY.ToString()),
            Parameter("route_state", ReadString(progress, "route_state")),
            Parameter(
                CommunityCenterDonationParameterProtocol.BundleDataKey,
                ReadString(bundle, "bundle_data_key")),
            Parameter(
                CommunityCenterDonationParameterProtocol.BundleId,
                ReadInt(bundle, "bundle_id").ToString()),
            Parameter(
                CommunityCenterDonationParameterProtocol.BundleAreaId,
                ReadInt(bundle, "area_id").ToString()),
            Parameter("bundle_area_name", ReadString(bundle, "area_name")),
            Parameter(
                CommunityCenterDonationParameterProtocol.BundleIngredientIndex,
                ReadInt(candidate, "ingredient_index").ToString()),
            Parameter("inventory_slot_index", ReadInt(candidate, "inventory_slot_index").ToString()),
            Parameter("item_id", ReadString(candidate, "item_id")),
            Parameter(
                CommunityCenterDonationParameterProtocol.QualifiedItemId,
                ReadString(candidate, "qualified_item_id")),
            Parameter("target_runtime_type", ReadString(candidate, "runtime_type")),
            Parameter("expected_item_quality", ReadInt(candidate, "quality").ToString()),
            Parameter(
                CommunityCenterDonationParameterProtocol.RequiredStack,
                ReadInt(candidate, "required_stack").ToString()),
            Parameter("inventory_item_total_before", ReadInt(candidate, "inventory_item_total_before").ToString()),
            Parameter("inventory_item_total_after", ReadInt(candidate, "inventory_item_total_after").ToString()),
            Parameter("expected_stack_before", ReadInt(candidate, "stack_before").ToString()),
            Parameter("expected_stack_after", ReadInt(candidate, "stack_after").ToString()),
            Parameter("bundle_required_slot_count", ReadInt(bundle, "required_slot_count").ToString()),
            Parameter("expected_bundle_completed_count_before", ReadInt(candidate, "completed_ingredient_count_before").ToString()),
            Parameter("expected_bundle_completed_count_after", ReadInt(candidate, "completed_ingredient_count_after").ToString()),
            Parameter("expected_bundle_complete_after", ReadBool(candidate, "completes_bundle") == true ? "true" : "false"),
            Parameter("expected_bundle_reward_available_after", ReadBool(candidate, "expected_bundle_reward_available_after") == true ? "true" : "false"),
            Parameter("expected_complete_bundle_count_after", ReadInt(candidate, "expected_complete_bundle_count_after").ToString()),
            Parameter("completes_area", ReadBool(candidate, "completes_area") == true ? "true" : "false"),
            Parameter("expected_area_complete_after", ReadBool(candidate, "expected_area_complete_after") == true ? "true" : "false"),
            Parameter("area_completion_mail_id", ReadString(bundle, "area_completion_mail_id")),
            Parameter("expected_area_completion_mail_pending_after", ReadBool(candidate, "expected_area_completion_mail_pending_after") == true ? "true" : "false"),
            Parameter("expected_bulletin_thank_you_pending_after", ReadBool(candidate, "expected_bulletin_thank_you_pending_after") == true ? "true" : "false"),
            Parameter("expected_all_areas_complete_after", ReadBool(candidate, "expected_all_areas_complete_after") == true ? "true" : "false"),
            Parameter("newly_appearing_note_area_ids_json", RawJson(candidate, "newly_appearing_note_area_ids")),
            Parameter("native_contract", "CommunityCenter.checkBundle_then_JunimoNoteMenu.receiveLeftClick_bundle_inventory_and_ingredient_slot_then_exitThisMenu")
        };
    }

    private static string CommunityCenterDonationExpectedEffect(JsonElement bundle, JsonElement candidate)
    {
        return "community_center.bundle=" + ReadInt(bundle, "bundle_id") +
            ":ingredient=" + ReadInt(candidate, "ingredient_index") + ":completed=true" +
            ";inventory_slot=" + ReadInt(candidate, "inventory_slot_index") + ":stack=" + ReadInt(candidate, "stack_after") +
            ";bundle_complete=" + (ReadBool(candidate, "completes_bundle") == true ? "true" : "false") +
            ";bundle_reward_available=" + (ReadBool(candidate, "expected_bundle_reward_available_after") == true ? "true" : "false") +
            ";area_complete=" + (ReadBool(candidate, "expected_area_complete_after") == true ? "true" : "false") +
            ";new_note_areas=" + RawJson(candidate, "newly_appearing_note_area_ids");
    }
}
