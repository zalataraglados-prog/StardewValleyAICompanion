using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.Plans;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Goals;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;
using StardewAI.Core.Verifier;
using StardewAI.Core.WorldModel;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Execution
{
    public sealed partial class ActionQueueCompiler
    {
        private const string TreeMossHarvestNativeContract =
            "MeleeWeapon(scythe) native tool lifecycle -> Tree.performToolAction -> Tree.CreateMossItem -> Game1.createMultipleItemDebris(Item.Stack=1 side effect) -> Tree.shake -> growthStage=11, seedless exact base Tree, no direct tree, RNG, debris, inventory, stat, or skill mutation";

        private static string[] ValidateMovementPlan(SmallModelAction action)
        {
            if (action.OptionId != "executor.move_to_tile")
            {
                return Array.Empty<string>();
            }

            return ReadIntParameter(action, "target_tile_x").HasValue && ReadIntParameter(action, "target_tile_y").HasValue
                ? Array.Empty<string>()
                : new[] { "movement_target_tile_required" };
        }

        private string[] ValidateClearObstaclePlan(
            SmallModelAction action,
            SnapshotEnvelope snapshot)
        {
            if (action.OptionId != "executor.clear_obstacle")
            {
                return Array.Empty<string>();
            }

            var reasons = new List<string>();
            var targetX = ReadIntParameter(action, "target_tile_x");
            var targetY = ReadIntParameter(action, "target_tile_y");
            if (!targetX.HasValue || !targetY.HasValue)
            {
                reasons.Add("clear_obstacle_target_tile_required");
            }
            if (ActionSeesActiveMenuOpen(action, snapshot))
            {
                reasons.Add("clear_obstacle_menu_must_be_clear");
            }

            if (targetX.HasValue && targetY.HasValue)
            {
                var clearIndex = clearObstacleValidationBySnapshot.GetValue(
                    snapshot,
                    BuildClearObstacleValidationIndex);
                if (clearIndex.OrdinaryObjects.TryGetValue((targetX.Value, targetY.Value), out var ordinary))
                {
                    var kind = ClearableObjectKind(ReadString(ordinary, "qualified_item_id"), ReadString(ordinary, "name"));
                    var toolReason = OrdinaryClearanceToolBlockReason(action, snapshot, kind);
                    if (toolReason is not null) reasons.Add(toolReason);
                }
                var target = clearIndex.TerrainFeatures.TryGetValue(
                    (targetX.Value, targetY.Value),
                    out var terrainFeature)
                        ? terrainFeature
                        : default;
                if (target.ValueKind == JsonValueKind.Object &&
                    (ReadString(target, "type") == "Tree" || ReadString(target, "type").EndsWith(".Tree", StringComparison.Ordinal)))
                {
                    if (string.Equals(ReadParameter(action, "clear_completion_mode"), "wild_tree_removed", StringComparison.Ordinal))
                    {
                        reasons.AddRange(ValidateWildTreeChopPlan(action, snapshot, target));
                        ValidateTreeWorkEnergy(action, snapshot, target, reasons, acquisition: true);
                    }
                    else if (string.Equals(ReadParameter(action, "clear_completion_mode"), "tree_moss_removed", StringComparison.Ordinal))
                    {
                        reasons.AddRange(ValidateTreeMossClearPlan(action, snapshot, target));
                    }
                    else
                    {
                        var status = ReadString(target, "tree_clear_executor_status");
                        if (!string.Equals(status, "ready", StringComparison.Ordinal))
                        {
                            reasons.Add(string.IsNullOrWhiteSpace(status) ? "tree_clear_projection_unavailable" : status);
                        }
                        ValidateTreeWorkEnergy(action, snapshot, target, reasons, acquisition: false);
                        ValidateTreeClearanceAxe(action, snapshot, target, reasons);
                        var expectedHits = NullableReadInt(target, "expected_axe_hits_to_clear");
                        var maximumHits = ReadIntParameter(action, "max_tool_swings");
                        if (!expectedHits.HasValue)
                        {
                            reasons.Add("tree_clear_expected_hits_unavailable");
                        }
                        else if (!maximumHits.HasValue || maximumHits.Value < expectedHits.Value)
                        {
                            reasons.Add("tree_clear_tool_swing_budget_insufficient");
                        }
                    }
                }

                var targetObject = clearIndex.Objects.TryGetValue(
                    (targetX.Value, targetY.Value),
                    out var obstacle)
                        ? obstacle
                        : default;
                if (targetObject.ValueKind == JsonValueKind.Object)
                {
                    var status = ReadString(targetObject, "clear_obstacle_executor_status");
                    if (!string.Equals(status, "ready", StringComparison.Ordinal))
                    {
                        reasons.Add(string.IsNullOrWhiteSpace(status) ? "object_clear_projection_unavailable" : status);
                    }
                    var expectedHits = NullableReadInt(targetObject, "expected_tool_hits_to_clear");
                    var maximumHits = ReadIntParameter(action, "max_tool_swings");
                    if (!expectedHits.HasValue || !maximumHits.HasValue || maximumHits.Value < expectedHits.Value)
                    {
                        reasons.Add("object_clear_tool_swing_budget_insufficient");
                    }
                    if (ReadIntParameter(action, "tool_slot_index") != NullableReadInt(targetObject, "tool_slot_index"))
                    {
                        reasons.Add("object_clear_tool_slot_drifted");
                    }
                    if (!string.Equals(ReadParameter(action, "required_tool_kind"), ReadString(targetObject, "required_tool_kind"), StringComparison.Ordinal))
                    {
                        reasons.Add("object_clear_required_tool_kind_drifted");
                    }
                    if (!string.Equals(ReadParameter(action, "skill_experience_projection_status"), "exact", StringComparison.Ordinal) ||
                        !string.Equals(ReadString(targetObject, "harvest_experience_projection_status"), "exact", StringComparison.Ordinal) ||
                        !string.Equals(ReadParameter(action, "skill_experience_skill_id"), ReadString(targetObject, "harvest_experience_skill_id"), StringComparison.Ordinal) ||
                        ReadIntParameter(action, "skill_experience_on_success_min") != NullableReadInt(targetObject, "harvest_experience_on_success_min") ||
                        ReadIntParameter(action, "skill_experience_on_success_max") != NullableReadInt(targetObject, "harvest_experience_on_success_max"))
                    {
                        reasons.Add("object_clear_experience_projection_drifted");
                    }
                    var actionOutputStatus = ReadParameter(action, "clear_output_projection_status") ?? string.Empty;
                    var targetOutputStatus = ReadString(targetObject, "clear_output_projection_status");
                    var nativeStochasticReceipt =
                        string.Equals(actionOutputStatus, "native_stochastic_receipt", StringComparison.Ordinal) &&
                        string.Equals(targetOutputStatus, "native_stochastic_receipt", StringComparison.Ordinal) &&
                        string.Equals(ReadString(targetObject, "qualified_item_id"), "(O)25", StringComparison.Ordinal);
                    if (!nativeStochasticReceipt &&
                        (!string.Equals(actionOutputStatus, "exact", StringComparison.Ordinal) ||
                        !string.Equals(targetOutputStatus, "exact", StringComparison.Ordinal) ||
                        !string.Equals(ReadParameter(action, "clear_output_items_json"), ReadString(targetObject, "clear_output_items_json"), StringComparison.Ordinal) ||
                        !string.Equals(ReadParameter(action, "clear_output_qualified_item_id") ?? string.Empty, ReadString(targetObject, "clear_output_qualified_item_id"), StringComparison.OrdinalIgnoreCase) ||
                        ReadIntParameter(action, "clear_output_quantity_min") != NullableReadInt(targetObject, "clear_output_quantity_min") ||
                        ReadIntParameter(action, "clear_output_quantity_max") != NullableReadInt(targetObject, "clear_output_quantity_max") ||
                        !string.Equals(ReadParameter(action, "clear_bonus_output_qualified_item_id") ?? string.Empty, ReadString(targetObject, "clear_bonus_output_qualified_item_id"), StringComparison.OrdinalIgnoreCase) ||
                        ReadIntParameter(action, "clear_bonus_output_quantity_min") != NullableReadInt(targetObject, "clear_bonus_output_quantity_min") ||
                        ReadIntParameter(action, "clear_bonus_output_quantity_max") != NullableReadInt(targetObject, "clear_bonus_output_quantity_max") ||
                        ReadIntParameter(action, "artifact_spots_dug_before") != NullableReadInt(targetObject, "artifact_spots_dug_before") ||
                        ReadIntParameter(action, "artifact_spots_dug_delta") != NullableReadInt(targetObject, "artifact_spots_dug_delta") ||
                        ReadIntParameter(action, "artifact_spots_dug_expected_after") != NullableReadInt(targetObject, "artifact_spots_dug_expected_after") ||
                        !string.Equals(ReadParameter(action, "clear_terrain_feature_expected_after") ?? string.Empty, ReadString(targetObject, "clear_terrain_feature_expected_after"), StringComparison.Ordinal) ||
                        ReadIntParameter(action, "defense_book_mail_before") != NullableReadInt(targetObject, "defense_book_mail_before") ||
                        ReadIntParameter(action, "defense_book_mail_expected_after") != NullableReadInt(targetObject, "defense_book_mail_expected_after")))
                    {
                        reasons.Add("object_clear_output_projection_drifted");
                    }
                }

            }

            return reasons.Distinct(StringComparer.Ordinal).ToArray();
        }

        private static ClearObstacleValidationIndex
            BuildClearObstacleValidationIndex(SnapshotEnvelope snapshot)
        {
            var terrainByTile = new Dictionary<
                (int X, int Y),
                JsonElement>();
            var terrainFeatures = ReadStateFieldValue(
                snapshot,
                "current_location",
                "terrain_features");
            if (terrainFeatures.HasValue &&
                terrainFeatures.Value.ValueKind == JsonValueKind.Array)
            {
                foreach (var feature in terrainFeatures.Value.EnumerateArray())
                {
                    if (feature.ValueKind == JsonValueKind.Object)
                    {
                        terrainByTile.TryAdd(
                            (ReadInt(feature, "tile_x"),
                                ReadInt(feature, "tile_y")),
                            feature);
                    }
                }
            }

            var objectsByTile = new Dictionary<
                (int X, int Y),
                JsonElement>();
            var ordinaryObjectsByTile = new Dictionary<(int X, int Y), JsonElement>();
            var objects = ReadStateFieldValue(
                snapshot,
                "current_location",
                "objects");
            if (objects.HasValue &&
                objects.Value.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in objects.Value.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.Object &&
                        ClearableObjectKind(ReadString(item, "qualified_item_id"), ReadString(item, "name")) is "weeds" or "stone")
                        ordinaryObjectsByTile.TryAdd((ReadInt(item, "tile_x"), ReadInt(item, "tile_y")), item);
                    if (item.ValueKind == JsonValueKind.Object &&
                        ReadString(item, "clear_kind") is
                            "twig" or "artifact_spot")
                    {
                        objectsByTile.TryAdd(
                            (ReadInt(item, "tile_x"),
                                ReadInt(item, "tile_y")),
                            item);
                    }
                }
            }

            foreach (var item in ReadRouteBlockerRows(snapshot, "objects"))
            {
                if (ClearableObjectKind(ReadString(item, "qualified_item_id"), ReadString(item, "name")) is "weeds" or "stone")
                    ordinaryObjectsByTile.TryAdd((ReadInt(item, "tile_x"), ReadInt(item, "tile_y")), item);
            }

            return new ClearObstacleValidationIndex(
                terrainByTile,
                objectsByTile,
                ordinaryObjectsByTile);
        }

        private sealed class ClearObstacleValidationIndex
        {
            public ClearObstacleValidationIndex(
                IReadOnlyDictionary<(int X, int Y), JsonElement>
                    terrainFeatures,
                IReadOnlyDictionary<(int X, int Y), JsonElement> objects,
                IReadOnlyDictionary<(int X, int Y), JsonElement> ordinaryObjects)
            {
                TerrainFeatures = terrainFeatures;
                Objects = objects;
                OrdinaryObjects = ordinaryObjects;
            }

            public IReadOnlyDictionary<(int X, int Y), JsonElement>
                TerrainFeatures { get; }

            public IReadOnlyDictionary<(int X, int Y), JsonElement> Objects
                { get; }
            public IReadOnlyDictionary<(int X, int Y), JsonElement> OrdinaryObjects
                { get; }
        }

        private static string[] ValidateTreeMossClearPlan(
            SmallModelAction action,
            SnapshotEnvelope snapshot,
            JsonElement target)
        {
            var reasons = new List<string>();
            var expectedOutputs = target.TryGetProperty("moss_harvest_output_items", out var outputs)
                ? JsonSerializer.Serialize(outputs)
                : string.Empty;
            var expectedHealthBefore = NullableReadDouble(target, "moss_harvest_health_before");
            var expectedHealthAfter = NullableReadDouble(target, "moss_harvest_health_after");
            if (!string.Equals(ReadStateFieldString(snapshot, "player", "location_id"), ReadParameter(action, "target_location"), StringComparison.OrdinalIgnoreCase))
            {
                reasons.Add("tree_moss_target_location_mismatch");
            }
            if (ReadString(target, "moss_harvest_status") != "ready" ||
                ReadString(target, "moss_harvest_completion_mode") != "tree_moss_removed")
            {
                reasons.Add("tree_moss_not_ready_by_transparent_state");
            }
            if (ReadParameter(action, "target_runtime_type") != "StardewValley.TerrainFeatures.Tree" ||
                ReadParameter(action, "moss_harvest_projection_status") != "exact_seedless_native_scythe_moss_branch" ||
                ReadString(target, "moss_harvest_output_projection_status") != "exact_seedless_native_scythe_moss_branch" ||
                ReadParameter(action, "moss_harvest_native_contract") != TreeMossHarvestNativeContract ||
                ReadString(target, "moss_harvest_native_contract") != TreeMossHarvestNativeContract)
            {
                reasons.Add("tree_moss_native_contract_incomplete");
            }
            if (ReadIntParameter(action, "max_tool_swings") != 1 ||
                ReadIntParameter(action, "tool_slot_index") != NullableReadInt(target, "moss_harvest_tool_slot_index") ||
                ReadParameter(action, "required_tool_kind") != "scythe" ||
                ReadString(target, "moss_harvest_required_tool_kind") != "scythe")
            {
                reasons.Add("tree_moss_tool_projection_drifted");
            }
            if (ReadParameter(action, "clear_output_projection_status") != "exact" ||
                string.IsNullOrWhiteSpace(expectedOutputs) ||
                !FruitTreeJsonEquivalent(ReadParameter(action, "clear_output_items_json") ?? string.Empty, expectedOutputs))
            {
                reasons.Add("tree_moss_output_projection_drifted");
            }
            if (ReadBoolParameter(action, "expected_tree_has_moss_before") != true ||
                ReadBoolParameter(action, "expected_tree_has_moss_after") != false ||
                ReadBoolParameter(action, "expected_tree_has_seed_before") != false ||
                ReadBoolParameter(action, "expected_tree_has_seed_after") != false ||
                ReadBoolParameter(action, "expected_tree_was_shaken_today_before") != ReadBool(target, "moss_harvest_was_shaken_today_before") ||
                ReadBoolParameter(action, "expected_tree_was_shaken_today_after") != true ||
                ReadIntParameter(action, "expected_tree_growth_stage_before") != NullableReadInt(target, "moss_harvest_growth_stage_before") ||
                ReadIntParameter(action, "expected_tree_growth_stage_after") != NullableReadInt(target, "moss_harvest_growth_stage_after") ||
                ReadDoubleParameter(action, "expected_tree_health_before") != expectedHealthBefore ||
                ReadDoubleParameter(action, "expected_tree_health_after") != expectedHealthAfter)
            {
                reasons.Add("tree_moss_tree_state_projection_drifted");
            }
            if (ReadLongActionParameter(action, "expected_moss_harvested_before") != ReadTreeMossLong(target, "moss_harvest_moss_harvested_before") ||
                ReadLongActionParameter(action, "expected_moss_harvested_after") != ReadTreeMossLong(target, "moss_harvest_moss_harvested_after") ||
                ReadIntParameter(action, "expected_foraging_experience_before") != NullableReadInt(target, "moss_harvest_foraging_experience_before") ||
                ReadIntParameter(action, "expected_foraging_experience_delta") != NullableReadInt(target, "moss_harvest_quantity") ||
                ReadIntParameter(action, "expected_foraging_experience_after") != NullableReadInt(target, "moss_harvest_foraging_experience_after"))
            {
                reasons.Add("tree_moss_stat_or_experience_projection_drifted");
            }
            return reasons.ToArray();
        }

        private static long? ReadLongActionParameter(SmallModelAction action, string name)
        {
            return long.TryParse(ReadParameter(action, name), out var value) ? value : null;
        }

        private static long? ReadTreeMossLong(JsonElement element, string property)
        {
            return element.ValueKind == JsonValueKind.Object &&
                element.TryGetProperty(property, out var value) &&
                value.ValueKind == JsonValueKind.Number &&
                value.TryGetInt64(out var parsed)
                    ? parsed
                    : null;
        }

        private static string[] ValidateFarmResourceClumpPlan(SmallModelAction action, SnapshotEnvelope snapshot)
        {
            if (action.OptionId != "executor.break_farm_resource_clump")
            {
                return Array.Empty<string>();
            }

            var reasons = new List<string>();
            var anchorX = ReadIntParameter(action, "resource_clump_tile_x");
            var anchorY = ReadIntParameter(action, "resource_clump_tile_y");
            var width = ReadIntParameter(action, "resource_clump_width");
            var height = ReadIntParameter(action, "resource_clump_height");
            var parentSheetIndex = ReadIntParameter(action, "resource_clump_parent_sheet_index");
            var targetX = ReadIntParameter(action, "target_tile_x");
            var targetY = ReadIntParameter(action, "target_tile_y");
            var standX = ReadIntParameter(action, "stand_tile_x");
            var standY = ReadIntParameter(action, "stand_tile_y");
            var toolSlot = ReadIntParameter(action, "tool_slot_index");
            var maximumHits = ReadIntParameter(action, "max_tool_swings");
            if (!anchorX.HasValue || !anchorY.HasValue || !width.HasValue || !height.HasValue ||
                !parentSheetIndex.HasValue || !targetX.HasValue || !targetY.HasValue ||
                !standX.HasValue || !standY.HasValue || !toolSlot.HasValue || !maximumHits.HasValue)
            {
                reasons.Add("farm_resource_clump_typed_target_fields_required");
                return reasons.ToArray();
            }
            if (ActionSeesActiveMenuOpen(action, snapshot))
            {
                reasons.Add("farm_resource_clump_menu_must_be_clear");
            }
            if (!string.Equals(ReadStateFieldString(snapshot, "player", "location_id"), "Farm", StringComparison.OrdinalIgnoreCase))
            {
                reasons.Add("farm_resource_clump_requires_loaded_farm");
            }
            if (!string.Equals(ReadParameter(action, "required_tool_kind"), "axe", StringComparison.Ordinal))
            {
                reasons.Add("farm_resource_clump_requires_axe");
            }
            if (width.Value < 1 || height.Value < 1 ||
                !TileInsideRectangle(targetX.Value, targetY.Value, anchorX.Value, anchorY.Value, width.Value, height.Value) ||
                TileInsideRectangle(standX.Value, standY.Value, anchorX.Value, anchorY.Value, width.Value, height.Value) ||
                Math.Abs(standX.Value - targetX.Value) + Math.Abs(standY.Value - targetY.Value) != 1)
            {
                reasons.Add("farm_resource_clump_hit_or_stand_geometry_invalid");
            }

            var clumps = ReadStateFieldValue(snapshot, "farm", "resource_clumps");
            var clump = clumps.HasValue && clumps.Value.ValueKind == JsonValueKind.Array
                ? clumps.Value.EnumerateArray().FirstOrDefault(row =>
                    ReadInt(row, "tile_x") == anchorX.Value &&
                    ReadInt(row, "tile_y") == anchorY.Value &&
                    ReadInt(row, "width") == width.Value &&
                    ReadInt(row, "height") == height.Value &&
                    ReadInt(row, "parent_sheet_index") == parentSheetIndex.Value)
                : default;
            if (clump.ValueKind != JsonValueKind.Object ||
                ReadString(clump, "clear_kind") is not ("resource_stump" or "hollow_log"))
            {
                reasons.Add("farm_resource_clump_target_not_found_or_drifted");
                return reasons.Distinct(StringComparer.Ordinal).ToArray();
            }

            var status = ReadString(clump, "clear_obstacle_executor_status");
            if (!string.Equals(status, "ready", StringComparison.Ordinal))
            {
                reasons.Add(string.IsNullOrWhiteSpace(status) ? "farm_resource_clump_projection_unavailable" : status);
            }
            var expectedHits = NullableReadInt(clump, "expected_tool_hits_to_clear");
            if (!expectedHits.HasValue || maximumHits.Value < expectedHits.Value)
            {
                reasons.Add("farm_resource_clump_tool_swing_budget_insufficient");
            }
            if (NullableReadInt(clump, "tool_slot_index") != toolSlot.Value)
            {
                reasons.Add("farm_resource_clump_tool_slot_drifted");
            }
            var expectedOutputs = ReadString(
                clump,
                "clear_expected_output_items_json");
            if (!string.Equals(
                    ReadString(clump, "clear_output_projection_status"),
                    "exact_vanilla_conservative_minimum",
                    StringComparison.Ordinal) ||
                string.IsNullOrWhiteSpace(expectedOutputs) ||
                string.IsNullOrWhiteSpace(
                    ReadString(clump, "clear_output_native_contract")) ||
                !FruitTreeJsonEquivalent(
                    ReadParameter(action, "expected_output_items_json") ??
                        string.Empty,
                    expectedOutputs) ||
                !string.Equals(
                    ReadParameter(action, "clear_output_projection_status"),
                    ReadString(clump, "clear_output_projection_status"),
                    StringComparison.Ordinal) ||
                !string.Equals(
                    ReadParameter(action, "clear_output_native_contract"),
                    ReadString(clump, "clear_output_native_contract"),
                    StringComparison.Ordinal))
            {
                reasons.Add("farm_resource_clump_output_projection_drifted");
            }

            return reasons.Distinct(StringComparer.Ordinal).ToArray();
        }

        private static SmallModelActionParameter[] BuildFarmResourceClumpParameters(
            SmallModelAction action,
            SnapshotEnvelope snapshot)
        {
            var boundNames = new HashSet<string>(StringComparer.Ordinal)
            {
                "expected_output_items_json",
                "clear_output_projection_status",
                "clear_output_native_contract"
            };
            var parameters = action.Parameters
                .Where(parameter => !boundNames.Contains(parameter.Name))
                .ToList();
            var anchorX = ReadIntParameter(action, "resource_clump_tile_x");
            var anchorY = ReadIntParameter(action, "resource_clump_tile_y");
            var clumps = ReadStateFieldValue(snapshot, "farm", "resource_clumps");
            var clump = anchorX.HasValue && anchorY.HasValue &&
                clumps.HasValue && clumps.Value.ValueKind == JsonValueKind.Array
                    ? clumps.Value.EnumerateArray().FirstOrDefault(row =>
                        ReadInt(row, "tile_x") == anchorX.Value &&
                        ReadInt(row, "tile_y") == anchorY.Value)
                    : default;
            if (clump.ValueKind == JsonValueKind.Object)
            {
                parameters.Add(Parameter(
                    "expected_output_items_json",
                    ReadString(clump, "clear_expected_output_items_json")));
                parameters.Add(Parameter(
                    "clear_output_projection_status",
                    ReadString(clump, "clear_output_projection_status")));
                parameters.Add(Parameter(
                    "clear_output_native_contract",
                    ReadString(clump, "clear_output_native_contract")));
            }
            return parameters.ToArray();
        }

        private static bool TileInsideRectangle(int x, int y, int anchorX, int anchorY, int width, int height)
        {
            return x >= anchorX && x < anchorX + width && y >= anchorY && y < anchorY + height;
        }

        private static string[] ValidateTillSoilPlan(SmallModelAction action, SnapshotEnvelope snapshot)
        {
            if (action.OptionId != "executor.till_soil")
            {
                return Array.Empty<string>();
            }

            var reasons = new List<string>();
            var targetX = ReadIntParameter(action, "target_tile_x");
            var targetY = ReadIntParameter(action, "target_tile_y");
            if (!targetX.HasValue || !targetY.HasValue)
            {
                reasons.Add("till_soil_target_tile_required");
            }

            if (ActionSeesActiveMenuOpen(action, snapshot))
            {
                reasons.Add("till_soil_menu_must_be_clear");
            }

            if (!TargetLocationMatchesCurrent(action, snapshot))
            {
                reasons.Add("till_soil_target_location_mismatch");
            }

            var currentEnergy = ReadStateFieldDoubleOptional(
                snapshot,
                "player",
                "energy");
            if (!currentEnergy.HasValue)
            {
                reasons.Add("till_soil_player_energy_unavailable");
            }
            else if (currentEnergy.Value <= 0d)
            {
                reasons.Add("till_soil_insufficient_stamina");
            }

            var buriedNutSourceKey = ReadParameter(action, "buried_nut_source_key");
            if (!string.IsNullOrWhiteSpace(buriedNutSourceKey) &&
                (!targetX.HasValue || !targetY.HasValue ||
                 !BuriedNutSourceContextAllows(
                     snapshot,
                     buriedNutSourceKey,
                     targetX.Value,
                     targetY.Value)))
            {
                reasons.Add("till_soil_buried_nut_source_projection_drifted");
            }

            return reasons.Distinct(StringComparer.Ordinal).ToArray();
        }

        private static bool BuriedNutSourceContextAllows(
            SnapshotEnvelope snapshot,
            string sourceKey,
            int targetX,
            int targetY)
        {
            var catalog = ReadStateFieldValue(
                snapshot,
                "world_progress",
                "golden_walnut_sources");
            if (!catalog.HasValue || catalog.Value.ValueKind != JsonValueKind.Object ||
                !catalog.Value.TryGetProperty("sources", out var sources) ||
                sources.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            var currentLocation = ReadStateFieldString(snapshot, "player", "location_id");
            return sources.EnumerateArray().Any(source =>
                source.ValueKind == JsonValueKind.Object &&
                string.Equals(ReadString(source, "source_key"), sourceKey, StringComparison.Ordinal) &&
                string.Equals(ReadString(source, "acquisition_option_id"), "executor.till_soil", StringComparison.Ordinal) &&
                string.Equals(ReadString(source, "action_binding_status"), "existing_action_family_bound", StringComparison.Ordinal) &&
                string.Equals(ReadString(source, "location_id"), currentLocation, StringComparison.OrdinalIgnoreCase) &&
                ReadNullableInt(source, "tile_x") == targetX &&
                ReadNullableInt(source, "tile_y") == targetY &&
                ReadInt(source, "remaining_quantity") > 0 &&
                ReadBool(source, "required_mail_satisfied") == true &&
                ReadBool(source, "spend_safe_before_resort") == true &&
                (!source.TryGetProperty("required_secret_note_satisfied", out var noteSatisfied) ||
                 noteSatisfied.ValueKind == JsonValueKind.True) &&
                ReadString(source, "runtime_source_validation_status") is
                    ("exact_current_world_buried_nut_point_present" or
                     "exact_current_world_journal_buried_tile_present_and_note_seen"));
        }

        private static string[] ValidatePlantSeedPlan(SmallModelAction action, SnapshotEnvelope snapshot)
        {
            if (action.OptionId != "executor.plant_seed")
            {
                return Array.Empty<string>();
            }

            var reasons = new List<string>();
            var targetX = ReadIntParameter(action, "target_tile_x");
            var targetY = ReadIntParameter(action, "target_tile_y");
            if (!targetX.HasValue || !targetY.HasValue)
            {
                reasons.Add("plant_seed_target_tile_required");
            }

            var seedId = ReadParameter(action, "seed_id");
            if (string.IsNullOrWhiteSpace(seedId))
            {
                seedId = ReadParameter(action, "shop_item_id");
            }

            if (string.IsNullOrWhiteSpace(seedId))
            {
                reasons.Add("plant_seed_seed_id_required");
            }

            var inventorySlot = ReadIntParameter(action, "inventory_slot_index");
            var legacySlot = ReadIntParameter(action, "slot_index");
            if (inventorySlot.HasValue && legacySlot.HasValue && inventorySlot != legacySlot)
                reasons.Add("plant_seed_inventory_slot_mismatch");

            if (ActionSeesActiveMenuOpen(action, snapshot))
            {
                reasons.Add("plant_seed_menu_must_be_clear");
            }

            if (targetX.HasValue &&
                targetY.HasValue &&
                !string.IsNullOrWhiteSpace(seedId) &&
                !PlantingContextAllows(snapshot, targetX.Value, targetY.Value, seedId,
                    inventorySlot ?? legacySlot))
            {
                reasons.Add("plant_seed_not_allowed_by_transparent_context");
            }

            return reasons.Distinct(StringComparer.Ordinal).ToArray();
        }

        internal static string[] ValidateHarvestCropPlan(SmallModelAction action, SnapshotEnvelope snapshot)
        {
            if (action.OptionId != "executor.harvest_crop")
            {
                return Array.Empty<string>();
            }

            var reasons = new List<string>();
            var targetX = ReadIntParameter(action, "target_tile_x");
            var targetY = ReadIntParameter(action, "target_tile_y");
            if (!targetX.HasValue || !targetY.HasValue)
            {
                reasons.Add("harvest_crop_target_tile_required");
            }

            if (ActionSeesActiveMenuOpen(action, snapshot))
            {
                reasons.Add("harvest_crop_menu_must_be_clear");
            }

            var targetLocation = ReadParameter(action, "target_location");
            if (!string.IsNullOrWhiteSpace(targetLocation) &&
                !string.Equals(targetLocation, "Farm", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(targetLocation, ReadStateFieldString(snapshot, "player", "location_id"), StringComparison.OrdinalIgnoreCase))
            {
                reasons.Add("harvest_crop_target_location_mismatch");
            }

            var crop = targetX.HasValue && targetY.HasValue
                ? HarvestCropAt(snapshot, targetX.Value, targetY.Value)
                : null;
            if (targetX.HasValue && targetY.HasValue &&
                (!crop.HasValue || ReadBool(crop.Value, "ready_for_harvest") != true))
            {
                reasons.Add("harvest_crop_not_ready_by_transparent_farm_state");
            }

            var expectedQualifiedItemId = ReadParameter(action, "harvest_item_qualified_id");
            if (crop.HasValue &&
                !string.IsNullOrWhiteSpace(expectedQualifiedItemId) &&
                !string.Equals(
                    ReadString(crop.Value, "harvest_item_qualified_id"),
                    expectedQualifiedItemId,
                    StringComparison.Ordinal))
            {
                reasons.Add("harvest_crop_item_identity_drifted");
            }

            var expectedItemProjectionStatus = ReadParameter(action, "harvest_item_projection_status");
            if (crop.HasValue &&
                !string.IsNullOrWhiteSpace(expectedItemProjectionStatus) &&
                !string.Equals(
                    ReadString(crop.Value, "harvest_item_projection_status"),
                    expectedItemProjectionStatus,
                    StringComparison.Ordinal))
            {
                reasons.Add("harvest_crop_item_projection_drifted");
            }

            var expectedForageCrop = ReadParameter(action, "forage_crop");
            if (crop.HasValue &&
                bool.TryParse(expectedForageCrop, out var expectedForageCropValue) &&
                ReadBool(crop.Value, "forage_crop") != expectedForageCropValue)
            {
                reasons.Add("harvest_crop_forage_identity_drifted");
            }

            var expectedForageCropId = ReadParameter(action, "forage_crop_id");
            if (crop.HasValue &&
                !string.IsNullOrWhiteSpace(expectedForageCropId) &&
                !string.Equals(
                    ReadString(crop.Value, "forage_crop_id"),
                    expectedForageCropId,
                    StringComparison.Ordinal))
            {
                reasons.Add("harvest_crop_forage_identity_drifted");
            }

            var method = ReadParameter(action, "harvest_method");
            if (crop.HasValue && string.IsNullOrWhiteSpace(method))
                method = ReadString(crop.Value, "harvest_method");
            var grab = string.Equals(method, "Grab", StringComparison.OrdinalIgnoreCase);
            if (crop.HasValue && (grab && expectedItemProjectionStatus == SpringOnionHarvestPolicy.Projection &&
                !IsSpringOnionGrab(crop.Value) || !grab && IsSpringOnionGrab(crop.Value)))
                reasons.Add("harvest_crop_spring_onion_identity_drifted");
            if (grab && (!crop.HasValue || !InventoryMayAcceptHarvestYield(snapshot, crop.Value)))
            {
                reasons.Add("harvest_crop_inventory_cannot_accept_grab_yield");
            }

            return reasons.Distinct(StringComparer.Ordinal).ToArray();
        }

        private static string[] ValidateHarvestGiantCropPlan(SmallModelAction action, SnapshotEnvelope snapshot)
        {
            if (action.OptionId != "executor.harvest_giant_crop")
            {
                return Array.Empty<string>();
            }

            var reasons = new List<string>();
            var targetX = ReadIntParameter(action, "target_tile_x");
            var targetY = ReadIntParameter(action, "target_tile_y");
            var standX = ReadIntParameter(action, "stand_tile_x");
            var standY = ReadIntParameter(action, "stand_tile_y");
            var anchorX = ReadIntParameter(action, "resource_clump_tile_x");
            var anchorY = ReadIntParameter(action, "resource_clump_tile_y");
            var width = ReadIntParameter(action, "resource_clump_width");
            var height = ReadIntParameter(action, "resource_clump_height");
            var parentSheetIndex = ReadIntParameter(action, "resource_clump_parent_sheet_index");
            var toolSlot = ReadIntParameter(action, "tool_slot_index");
            var maximumHits = ReadIntParameter(action, "max_tool_swings");
            if (!targetX.HasValue || !targetY.HasValue || !standX.HasValue || !standY.HasValue ||
                !anchorX.HasValue || !anchorY.HasValue || !width.HasValue || !height.HasValue ||
                !parentSheetIndex.HasValue || !toolSlot.HasValue || !maximumHits.HasValue)
            {
                reasons.Add("harvest_giant_crop_typed_target_fields_required");
            }

            if (ActionSeesActiveMenuOpen(action, snapshot))
            {
                reasons.Add("harvest_giant_crop_menu_must_be_clear");
            }

            var targetLocation = ReadParameter(action, "target_location");
            if (!string.IsNullOrWhiteSpace(targetLocation) &&
                !string.Equals(targetLocation, ReadStateFieldString(snapshot, "player", "location_id"), StringComparison.OrdinalIgnoreCase))
            {
                reasons.Add("harvest_giant_crop_target_location_mismatch");
            }

            var clump = targetX.HasValue && targetY.HasValue
                ? GiantCropResourceClumpAt(snapshot, targetX.Value, targetY.Value)
                : null;
            if (!clump.HasValue)
            {
                reasons.Add("harvest_giant_crop_not_verified_by_transparent_resource_clump");
            }
            else if (anchorX.HasValue && anchorY.HasValue && width.HasValue && height.HasValue &&
                parentSheetIndex.HasValue && toolSlot.HasValue && maximumHits.HasValue &&
                (ReadInt(clump.Value, "tile_x") != anchorX.Value ||
                 ReadInt(clump.Value, "tile_y") != anchorY.Value ||
                 ReadInt(clump.Value, "width") != width.Value ||
                 ReadInt(clump.Value, "height") != height.Value ||
                 ReadInt(clump.Value, "parent_sheet_index") != parentSheetIndex.Value ||
                 NullableReadInt(clump.Value, "tool_slot_index") != toolSlot.Value ||
                 !string.Equals(ReadString(clump.Value, "runtime_type"), ReadParameter(action, "target_runtime_type"), StringComparison.Ordinal) ||
                 !string.Equals(ReadParameter(action, "required_tool_kind"), "axe", StringComparison.Ordinal) ||
                 maximumHits.Value < Math.Max(1, NullableReadInt(clump.Value, "expected_tool_hits_to_clear") ?? int.MaxValue)))
            {
                reasons.Add("harvest_giant_crop_transparent_target_or_tool_projection_drifted");
            }

            if (targetX.HasValue && targetY.HasValue && standX.HasValue && standY.HasValue &&
                anchorX.HasValue && anchorY.HasValue && width.HasValue && height.HasValue &&
                (width.Value < 1 || height.Value < 1 ||
                 !TileInsideRectangle(targetX.Value, targetY.Value, anchorX.Value, anchorY.Value, width.Value, height.Value) ||
                 TileInsideRectangle(standX.Value, standY.Value, anchorX.Value, anchorY.Value, width.Value, height.Value) ||
                 Math.Abs(standX.Value - targetX.Value) + Math.Abs(standY.Value - targetY.Value) != 1))
            {
                reasons.Add("harvest_giant_crop_hit_or_stand_geometry_invalid");
            }

            return reasons.Distinct(StringComparer.Ordinal).ToArray();
        }

        private static string[] ValidatePickupDebrisPlan(SmallModelAction action, SnapshotEnvelope snapshot)
        {
            if (action.OptionId != "executor.pickup_debris")
            {
                return Array.Empty<string>();
            }

            var reasons = new List<string>();
            var targetX = ReadIntParameter(action, "target_tile_x");
            var targetY = ReadIntParameter(action, "target_tile_y");
            if (!targetX.HasValue || !targetY.HasValue)
            {
                reasons.Add("pickup_debris_target_tile_required");
            }

            if (ActionSeesActiveMenuOpen(action, snapshot))
            {
                reasons.Add("pickup_debris_menu_must_be_clear");
            }

            var targetLocation = ReadParameter(action, "target_location");
            if (!string.IsNullOrWhiteSpace(targetLocation) &&
                !string.Equals(targetLocation, ReadStateFieldString(snapshot, "player", "location_id"), StringComparison.OrdinalIgnoreCase))
            {
                reasons.Add("pickup_debris_target_location_mismatch");
            }

            var deferredSourceKind = ReadParameter(
                action,
                "deferred_pickup_source_kind");
            if (!string.IsNullOrWhiteSpace(deferredSourceKind))
            {
                reasons.AddRange(ValidateDeferredPickupPlan(
                    action,
                    snapshot,
                    deferredSourceKind,
                    targetX,
                    targetY));
                return reasons.Distinct(StringComparer.Ordinal).ToArray();
            }

            JsonElement? targetDebris = null;
            if (targetX.HasValue && targetY.HasValue)
            {
                targetDebris = DebrisAt(
                    snapshot,
                    targetLocation,
                    targetX.Value,
                    targetY.Value,
                    ReadIntParameter(action, "debris_index"));
                if (!targetDebris.HasValue)
                {
                    reasons.Add("pickup_debris_not_verified_by_transparent_current_location_state");
                }
            }

            if (targetDebris.HasValue &&
                !PickupInventoryCapacity.MayAcceptDebris(snapshot, targetDebris.Value))
            {
                reasons.Add("pickup_debris_inventory_cannot_accept_item");
            }
            if (targetDebris.HasValue &&
                !PickupDebrisIdentityMatches(action, targetDebris.Value))
            {
                reasons.Add("pickup_debris_item_identity_drifted");
            }
            if (targetDebris.HasValue &&
                !PickupDebrisContextTagsMatch(action, targetDebris.Value))
            {
                reasons.Add("pickup_debris_context_tags_drifted");
            }

            return reasons.Distinct(StringComparer.Ordinal).ToArray();
        }

        private static string[] ValidateWaterCropPlan(SmallModelAction action, SnapshotEnvelope snapshot)
        {
            if (action.OptionId != "executor.water_crop")
            {
                return Array.Empty<string>();
            }

            var reasons = new List<string>();
            var targetX = ReadIntParameter(action, "target_tile_x");
            var targetY = ReadIntParameter(action, "target_tile_y");
            if (!targetX.HasValue || !targetY.HasValue)
            {
                reasons.Add("water_crop_target_tile_required");
            }
            if (ActionSeesActiveMenuOpen(action, snapshot))
            {
                reasons.Add("water_crop_menu_must_be_clear");
            }
            if (!TargetLocationMatchesCurrent(action, snapshot))
            {
                reasons.Add("water_crop_target_location_mismatch");
            }
            if (targetX.HasValue && targetY.HasValue)
            {
                var crop = HarvestCropAt(snapshot, targetX.Value, targetY.Value);
                if (!crop.HasValue || ReadBool(crop.Value, "needs_watering") != true)
                {
                    reasons.Add("water_crop_not_needed_by_transparent_current_location_state");
                }
            }

            return reasons.Distinct(StringComparer.Ordinal).ToArray();
        }

        private static string[] ValidateApplyFertilizerPlan(SmallModelAction action, SnapshotEnvelope snapshot)
        {
            if (action.OptionId != "executor.apply_fertilizer")
            {
                return Array.Empty<string>();
            }

            var reasons = new List<string>();
            var targetX = ReadIntParameter(action, "target_tile_x");
            var targetY = ReadIntParameter(action, "target_tile_y");
            var qualifiedItemId = ReadParameter(action, "qualified_item_id");
            var slotIndex = ReadIntParameter(action, "slot_index");
            if (!targetX.HasValue || !targetY.HasValue)
            {
                reasons.Add("apply_fertilizer_target_tile_required");
            }
            if (string.IsNullOrWhiteSpace(qualifiedItemId) || !slotIndex.HasValue)
            {
                reasons.Add("apply_fertilizer_inventory_identity_required");
            }
            if (ActionSeesActiveMenuOpen(action, snapshot))
            {
                reasons.Add("apply_fertilizer_menu_must_be_clear");
            }
            if (!TargetLocationMatchesCurrent(action, snapshot))
            {
                reasons.Add("apply_fertilizer_target_location_mismatch");
            }
            if (targetX.HasValue && targetY.HasValue && !string.IsNullOrWhiteSpace(qualifiedItemId) &&
                !FertilizerContextAllows(snapshot, targetX.Value, targetY.Value, qualifiedItemId, slotIndex))
            {
                reasons.Add("apply_fertilizer_not_allowed_by_transparent_context");
            }

            return reasons.Distinct(StringComparer.Ordinal).ToArray();
        }

        private static bool TargetLocationMatchesCurrent(SmallModelAction action, SnapshotEnvelope snapshot)
        {
            var targetLocation = ReadParameter(action, "target_location");
            return string.IsNullOrWhiteSpace(targetLocation) ||
                string.Equals(targetLocation, "current_location", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(targetLocation, ReadStateFieldString(snapshot, "player", "location_id"), StringComparison.OrdinalIgnoreCase);
        }

        private static bool FertilizerContextAllows(
            SnapshotEnvelope snapshot,
            int targetX,
            int targetY,
            string qualifiedItemId,
            int? slotIndex)
        {
            var context = ReadStateFieldValue(snapshot, "current_location", "planting_context");
            if (!context.HasValue || context.Value.ValueKind != JsonValueKind.Object ||
                !context.Value.TryGetProperty("hoe_dirt_tiles", out var tiles) || tiles.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            foreach (var tile in tiles.EnumerateArray())
            {
                if (tile.ValueKind != JsonValueKind.Object || ReadInt(tile, "tile_x") != targetX || ReadInt(tile, "tile_y") != targetY ||
                    !tile.TryGetProperty("fertilizer_results", out var results) || results.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                return results.EnumerateArray().Any(result =>
                    result.ValueKind == JsonValueKind.Object &&
                    string.Equals(ReadString(result, "qualified_item_id"), qualifiedItemId, StringComparison.OrdinalIgnoreCase) &&
                    (!slotIndex.HasValue || NullableReadInt(result, "slot_index") == slotIndex) &&
                    ReadInt(result, "stack") > 0 &&
                    ReadBool(result, "hard_rule_allows_application") == true);
            }

            return false;
        }

        private static bool PickupDebrisIdentityMatches(
            SmallModelAction action,
            JsonElement debris)
        {
            var requestedItemId =
                ReadParameter(action, "item_id") ?? string.Empty;
            var requestedQualifiedItemId =
                ReadParameter(action, "qualified_item_id") ?? string.Empty;
            if ((!string.IsNullOrWhiteSpace(requestedItemId) ||
                 !string.IsNullOrWhiteSpace(requestedQualifiedItemId)) &&
                !ItemHarvestIdentityMatches(
                    ReadString(debris, "item_id"),
                    ReadString(debris, "qualified_item_id"),
                    !string.IsNullOrWhiteSpace(requestedQualifiedItemId)
                        ? requestedQualifiedItemId
                        : requestedItemId))
            {
                return false;
            }

            var requestedQuality = ReadIntParameter(action, "item_quality");
            return !requestedQuality.HasValue ||
                requestedQuality.Value == ReadInt(debris, "item_quality");
        }

        private static bool PickupDebrisContextTagsMatch(
            SmallModelAction action,
            JsonElement debris)
        {
            var projectedJson =
                ReadParameter(action, "debris_context_tags_json");
            if (string.IsNullOrWhiteSpace(projectedJson))
            {
                return true;
            }

            string[] projected;
            try
            {
                projected = JsonSerializer.Deserialize<string[]>(
                    projectedJson) ?? Array.Empty<string>();
            }
            catch (JsonException)
            {
                return false;
            }

            if (!debris.TryGetProperty("item", out var item) ||
                item.ValueKind != JsonValueKind.Object)
            {
                return projected.Length == 0;
            }

            return new HashSet<string>(
                    projected,
                    StringComparer.Ordinal)
                .SetEquals(ReadQuestStringArray(item, "context_tags"));
        }

        private static JsonElement? DebrisAt(
            SnapshotEnvelope snapshot,
            string? targetLocation,
            int targetX,
            int targetY,
            int? debrisIndex)
        {
            var playerLocation = ReadStateFieldString(snapshot, "player", "location_id");
            var effectiveTargetLocation = string.IsNullOrWhiteSpace(targetLocation)
                ? playerLocation
                : targetLocation;
            var debris = string.IsNullOrWhiteSpace(effectiveTargetLocation) ||
                string.Equals(effectiveTargetLocation, playerLocation, StringComparison.OrdinalIgnoreCase)
                    ? ReadStateFieldValue(snapshot, "current_location", "debris")
                    : null;
            if ((!debris.HasValue || debris.Value.ValueKind != JsonValueKind.Array) &&
                string.Equals(effectiveTargetLocation, "Farm", StringComparison.OrdinalIgnoreCase))
            {
                debris = ReadStateFieldValue(snapshot, "farm", "debris");
            }
            if (!debris.HasValue || debris.Value.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            foreach (var item in debris.Value.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                if (debrisIndex.HasValue && ReadInt(item, "debris_index") != debrisIndex.Value)
                {
                    continue;
                }

                if (DebrisHasChunkAt(item, targetX, targetY))
                {
                    return item;
                }
            }

            return null;
        }

        private static bool DebrisHasChunkAt(JsonElement debris, int targetX, int targetY)
        {
            if (!debris.TryGetProperty("chunks", out var chunks) || chunks.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            foreach (var chunk in chunks.EnumerateArray())
            {
                if (chunk.ValueKind == JsonValueKind.Object &&
                    ReadInt(chunk, "tile_x") == targetX &&
                    ReadInt(chunk, "tile_y") == targetY)
                {
                    return true;
                }
            }

            return false;
        }

        private static string[] ValidateCollectMachineOutputPlan(SmallModelAction action, SnapshotEnvelope snapshot)
        {
            if (action.OptionId != "executor.collect_machine_output")
            {
                return Array.Empty<string>();
            }

            var reasons = new List<string>();
            var targetX = ReadIntParameter(action, "target_tile_x");
            var targetY = ReadIntParameter(action, "target_tile_y");
            if (!targetX.HasValue || !targetY.HasValue)
            {
                reasons.Add("collect_machine_output_target_tile_required");
            }

            if (ActionSeesActiveMenuOpen(action, snapshot))
            {
                reasons.Add("collect_machine_output_menu_must_be_clear");
            }

            var targetLocation = ReadParameter(action, "target_location");
            var machineLocation = ReadParameter(action, "machine_location_id");
            if (string.IsNullOrWhiteSpace(targetLocation) ||
                !string.Equals(targetLocation, ReadStateFieldString(snapshot, "player", "location_id"), StringComparison.OrdinalIgnoreCase))
            {
                reasons.Add("collect_machine_output_target_location_mismatch");
            }
            if (string.IsNullOrWhiteSpace(machineLocation) ||
                !string.Equals(machineLocation, targetLocation, StringComparison.OrdinalIgnoreCase))
            {
                reasons.Add("collect_machine_output_machine_location_mismatch");
            }

            JsonElement? machine = null;
            if (targetX.HasValue && targetY.HasValue)
            {
                machine = MachineAt(snapshot, targetLocation, targetX.Value, targetY.Value);
                if (!machine.HasValue)
                {
                    reasons.Add("collect_machine_output_not_verified_by_transparent_farm_state");
                }
            }

            if (machine.HasValue)
            {
                if (MachineUsesIncubatorCompletion(
                        machine.Value))
                {
                    reasons.Add(
                        "collect_machine_output_requires_incubator_hatch_flow");
                }
                if (ReadBool(machine.Value, "ready_for_harvest") != true)
                {
                    reasons.Add("collect_machine_output_not_ready");
                }

                if (!machine.Value.TryGetProperty("held_item", out var heldItem) ||
                    heldItem.ValueKind != JsonValueKind.Object ||
                    string.IsNullOrWhiteSpace(ReadString(heldItem, "qualified_item_id")))
                {
                    reasons.Add("collect_machine_output_item_unavailable");
                }
                else
                {
                    var requestedQualifiedId = ReadParameter(action, "qualified_item_id");
                    if (!string.IsNullOrWhiteSpace(requestedQualifiedId) &&
                        !string.Equals(ReadString(heldItem, "qualified_item_id"), requestedQualifiedId, StringComparison.OrdinalIgnoreCase))
                    {
                        reasons.Add("collect_machine_output_item_mismatch");
                    }

                    if (ReadIntParameter(action, "output_store_price") is int quoted &&
                        (quoted != NullableReadInt(machine.Value, "held_item_sell_to_store_price") ||
                         ReadIntParameter(action, "output_stack") != NullableReadInt(heldItem, "stack")))
                        reasons.Add("collect_machine_output_store_quote_drifted");
                    if (!InventoryMayAcceptMachineOutput(snapshot, heldItem))
                    {
                        reasons.Add("collect_machine_output_inventory_cannot_accept_item");
                    }
                }

                var expectedDeltasJson = ReadParameter(action, "expected_skill_experience_deltas_json");
                var expectedMasteryDelta = ReadIntParameter(action, "expected_mastery_experience_delta");
                if (string.IsNullOrWhiteSpace(expectedDeltasJson) || !expectedMasteryDelta.HasValue ||
                    !string.Equals(ReadParameter(action, "machine_harvest_experience_raw"), ReadString(machine.Value, "harvest_experience_raw"), StringComparison.Ordinal) ||
                    !string.Equals(expectedDeltasJson, ReadString(machine.Value, "harvest_experience_deltas_json"), StringComparison.Ordinal) ||
                    expectedMasteryDelta.Value != ReadInt(machine.Value, "harvest_mastery_experience_delta") ||
                    !string.Equals(ReadParameter(action, "skill_experience_projection_status"), ReadString(machine.Value, "harvest_experience_projection_status"), StringComparison.Ordinal) ||
                    !string.Equals(ReadParameter(action, "skill_experience_condition"), "native_machine_output_collection", StringComparison.Ordinal))
                {
                    reasons.Add("collect_machine_output_experience_projection_drifted");
                }
            }

            return reasons.Distinct(StringComparer.Ordinal).ToArray();
        }

        private static JsonElement? MachineAt(SnapshotEnvelope snapshot, string? locationId, int targetX, int targetY)
        {
            var machines = ReadStateFieldValue(snapshot, "farm", "machines");
            if (!machines.HasValue || machines.Value.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            foreach (var machine in machines.Value.EnumerateArray())
            {
                if (machine.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }
                var machineLocation = ReadString(machine, "location_id");
                if (string.IsNullOrWhiteSpace(machineLocation))
                {
                    machineLocation = "Farm";
                }
                if (string.Equals(machineLocation, locationId, StringComparison.OrdinalIgnoreCase) &&
                    ReadInt(machine, "tile_x") == targetX &&
                    ReadInt(machine, "tile_y") == targetY)
                {
                    return machine;
                }
            }

            return null;
        }

        private static bool InventoryMayAcceptMachineOutput(SnapshotEnvelope snapshot, JsonElement heldItem)
        {
            var qualifiedItemId = ReadString(heldItem, "qualified_item_id");
            if (string.IsNullOrWhiteSpace(qualifiedItemId))
            {
                return false;
            }

            var capacity = ReadStateFieldValue(snapshot, "player", "inventory_capacity");
            if (capacity.HasValue && capacity.Value.ValueKind == JsonValueKind.Object)
            {
                if (ReadBool(capacity.Value, "has_empty_slot") == true ||
                    ReadInt(capacity.Value, "empty_slots") > 0)
                {
                    return true;
                }
            }

            var inventory = ReadStateFieldValue(snapshot, "player", "inventory");
            if (!inventory.HasValue || inventory.Value.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            var quality = ReadInt(heldItem, "quality");
            var stack = Math.Max(1, ReadInt(heldItem, "stack"));
            foreach (var item in inventory.Value.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                if (ReadBool(item, "is_empty") == true || string.IsNullOrWhiteSpace(ReadString(item, "qualified_item_id")))
                {
                    return true;
                }

                if (string.Equals(ReadString(item, "qualified_item_id"), qualifiedItemId, StringComparison.OrdinalIgnoreCase) &&
                    ReadInt(item, "quality") == quality &&
                    ReadInt(item, "maximum_stack_size") - ReadInt(item, "stack") >= stack)
                {
                    return true;
                }
            }

            return false;
        }

        internal string[] ValidateLoadMachineInputPlan(
            SmallModelAction action,
            SnapshotEnvelope snapshot,
            StardewAI.Contracts.Strategy.StrategyCommitmentLedger?
                commitmentLedger, MachineLoadBudget machineLoads)
        {
            if (action.OptionId != "executor.load_machine_input")
            {
                return Array.Empty<string>();
            }

            var reasons = new List<string>();
            var taskMachineSource = string.Equals(
                ReadParameter(action, "quest_acquisition_source_step"),
                "true",
                StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(
                    ReadParameter(action, "quest_candidate_id"));
            var activeReservations = commitmentLedger?.MaterialReservations.Any(reservation =>
                reservation.Status == StardewAI.Contracts.Strategy.StrategyCommitmentStatuses.Active) == true;
            if (taskMachineSource && activeReservations &&
                !(string.Equals(
                      ReadParameter(
                          action,
                          "machine_support_demand_class"),
                      "priority_task_requirement",
                      StringComparison.Ordinal) &&
                  string.Equals(
                      ReadParameter(
                          action,
                          "material_reservation_guard_status"),
                      "ready",
                      StringComparison.Ordinal)))
            {
                reasons.Add(
                    "task_machine_input_active_material_reservations_require_projection");
            }
            var targetX = ReadIntParameter(action, "target_tile_x");
            var targetY = ReadIntParameter(action, "target_tile_y");
            var inputSlot = ReadIntParameter(action, "input_slot_index");
            if (!targetX.HasValue || !targetY.HasValue)
            {
                reasons.Add("load_machine_input_target_tile_required");
            }

            if (!inputSlot.HasValue)
            {
                reasons.Add("load_machine_input_slot_required");
            }

            if (ActionSeesActiveMenuOpen(action, snapshot))
            {
                reasons.Add("load_machine_input_menu_must_be_clear");
            }

            var targetLocation = ReadParameter(action, "target_location");
            var machineLocation = ReadParameter(action, "machine_location_id");
            if (string.IsNullOrWhiteSpace(targetLocation) ||
                !string.Equals(targetLocation, ReadStateFieldString(snapshot, "player", "location_id"), StringComparison.OrdinalIgnoreCase))
            {
                reasons.Add("load_machine_input_target_location_mismatch");
            }
            if (string.IsNullOrWhiteSpace(machineLocation) ||
                !string.Equals(machineLocation, targetLocation, StringComparison.OrdinalIgnoreCase))
            {
                reasons.Add("load_machine_input_machine_location_mismatch");
            }

            JsonElement? machine = null;
            JsonElement? selectedInput = null;
            if (targetX.HasValue && targetY.HasValue)
            {
                machine = MachineAt(snapshot, targetLocation, targetX.Value, targetY.Value);
                if (!machine.HasValue)
                {
                    reasons.Add("load_machine_input_not_verified_by_transparent_farm_state");
                }
            }

            if (machine.HasValue)
            {
                if (!machine.Value.TryGetProperty("machine_execution_semantics", out var executionSemantics) ||
                    executionSemantics.ValueKind != JsonValueKind.Object ||
                    ReadString(executionSemantics, "execution_status") is not ("available_data_driven" or "available_native_runtime_override"))
                {
                    reasons.Add("load_machine_input_execution_semantics_not_supported");
                }

                if (ReadInt(machine.Value, "minutes_until_ready") > 0 || ReadBool(machine.Value, "ready_for_harvest") == true)
                {
                    reasons.Add("load_machine_input_target_busy");
                }

                JsonElement? input = null;
                if (inputSlot.HasValue)
                {
                    input = MachineLoadableInputAt(machine.Value, inputSlot.Value);
                    selectedInput = input;
                    if (!input.HasValue)
                    {
                        reasons.Add("load_machine_input_not_verified_by_transparent_probe");
                    }
                }

                if (input.HasValue)
                {
                    if (MachineUsesIncubatorCompletion(
                            machine.Value) &&
                        !IncubatorLoadPredictionMatches(
                            action,
                            input.Value))
                    {
                        reasons.Add(
                            "load_machine_input_requires_incubator_hatch_flow");
                    }
                    if (!string.Equals(
                            ReadString(input.Value, "load_executor_status"),
                            "covered_for_runtime_load",
                            StringComparison.Ordinal))
                    {
                        reasons.Add("load_machine_input_runtime_load_not_verified");
                    }
                    if (!input.Value.TryGetProperty(
                            "predicted_output",
                            out var predictedOutput) ||
                        predictedOutput.ValueKind !=
                            JsonValueKind.Object)
                    {
                        reasons.Add(
                            "load_machine_input_prediction_not_trainable");
                    }
                    else
                    {
                        var trainingContract =
                            MachinePredictionTrainingPolicy
                                .ReadContract(
                                    predictedOutput,
                                    ReadString(
                                        input.Value,
                                        "qualified_item_id"));
                        if (!trainingContract.Supported)
                        {
                            reasons.Add(
                                "load_machine_input_prediction_not_trainable");
                        }
                        else if (trainingContract.Kind ==
                            "complete_distribution" &&
                            (!string.Equals(
                                ReadParameter(
                                    action,
                                    "machine_prediction_training_kind"),
                                trainingContract.Kind,
                                StringComparison.Ordinal) ||
                             !string.Equals(
                                ReadParameter(
                                    action,
                                    "machine_special_prediction_model_id"),
                                trainingContract.ModelId,
                                StringComparison.Ordinal) ||
                             !string.Equals(
                                ReadParameter(
                                    action,
                                    "machine_output_distribution_outcome_kind"),
                                trainingContract.OutcomeKind,
                                StringComparison.Ordinal) ||
                             !string.Equals(
                                ReadParameter(
                                    action,
                                    "machine_prediction_contract_fingerprint"),
                                trainingContract.Fingerprint,
                                StringComparison.Ordinal) ||
                             !AnvilReforgeUtilityParametersMatch(
                                action,
                                predictedOutput) ||
                             !AnvilReforgeLoadoutParametersMatch(
                                action,
                                snapshot,
                                trainingContract.OutcomeKind)))
                        {
                            reasons.Add(
                                "load_machine_input_distribution_contract_mismatch");
                        }
                    }

                    var requestedQualifiedId = ReadParameter(action, "qualified_item_id");
                    if (!string.IsNullOrWhiteSpace(requestedQualifiedId) &&
                        !string.Equals(ReadString(input.Value, "qualified_item_id"), requestedQualifiedId, StringComparison.OrdinalIgnoreCase))
                    {
                        reasons.Add("load_machine_input_item_mismatch");
                    }
                }
            }

            if (machine.HasValue && selectedInput.HasValue &&
                targetX.HasValue && targetY.HasValue)
            {
                if (!CandidateOptionAvailabilityEvaluator.MachineLoadQuoteMatches(snapshot, machine.Value,
                    selectedInput.Value, ReadIntParameter(action, "machine_input_required_count"),
                    ReadIntParameter(action, "input_sale_price"), ReadIntParameter(action, "machine_input_opportunity_cost"),
                    ReadIntParameter(action, "predicted_output_net_value"),
                    ReadIntParameter(action, "machine_additional_consumed_total_value")))
                    reasons.Add("load_machine_input_batch_quote_drifted");
                var targetIntent =
                    MachineSupportIntentProjection.SelectForLoad(
                        commitmentLedger,
                        ReadString(
                            machine.Value,
                            "qualified_item_id"),
                        targetLocation ?? string.Empty,
                        targetX.Value,
                        targetY.Value);
                var supportIntent = MachineSupportIntentProjection.ForInput(targetIntent, snapshot, selectedInput.Value);
                var storeNet = MachineSupportIntentProjection.CurrentInputNetValue(
                    machine.Value, selectedInput.Value, useStorePrices: true);
                if (ReadIntParameter(action, "machine_input_store_net_value") is int quotedNet && quotedNet != storeNet)
                    reasons.Add("load_machine_input_store_quote_drifted");
                var viableSlots = MachineInvestmentWindow.ViableSlots(supportIntent, snapshot, commitmentLedger, machine.Value);
                var supportContinuation = MachineSupportIntentProjection.Load(supportIntent, storeNet,
                    viableSlots is null || viableSlots.Contains(inputSlot!.Value));
                if (supportContinuation.Status == "blocked_investment_window")
                    reasons.Add(supportContinuation.Reason);
                if ((supportIntent is not null ||
                     !string.IsNullOrWhiteSpace(ReadParameter(
                         action,
                         "machine_support_continuation_status"))) &&
                    !MachineSupportContinuationMatches(
                        action,
                        supportContinuation))
                {
                    reasons.Add(
                        "load_machine_input_support_intent_drifted");
                }
                var stamped = !string.IsNullOrEmpty(ReadParameter(action, "material_reservation_guard_status"));
                if (stamped && commitmentLedger is null)
                    reasons.Add("load_machine_input_material_reservation_projection_drifted");
                var requiredCount = MachineSupportIntentProjection.RequiredInputCount(selectedInput.Value);
                var available = ReadInt(selectedInput.Value, "stack");
                if (commitmentLedger is not null && (supportIntent is not null || stamped || activeReservations))
                {
                    var reservationGuard =
                        new MachineInputMaterialReservationGuard()
                            .Evaluate(
                                snapshot,
                                commitmentLedger,
                                inputSlot!.Value,
                                ReadString(
                                    selectedInput.Value,
                                    "qualified_item_id"),
                                requiredCount, AcquisitionMachineInput);
                    if (reservationGuard.AvailableQuantity is int free) available = Math.Min(available, free);
                    if (!reservationGuard.Ready)
                    {
                        reasons.AddRange(
                            reservationGuard.BlockingReasons);
                    }
                    if (!MachineInputReservationMatches(
                            action,
                            reservationGuard,
                            supportIntent is not null || activeReservations || requiredCount > 0 ? requiredCount : null))
                    {
                        reasons.Add(
                            "load_machine_input_material_reservation_projection_drifted");
                    }
                }
                var extraError = CandidateOptionAvailabilityEvaluator.MachineExtras(snapshot, commitmentLedger,
                    machine.Value.TryGetProperty("machine_data", out var data) ? data : default,
                    selectedInput.Value, out var supply, out var extras);
                if (extraError is not null) reasons.Add(extraError);
                if (reasons.Count == 0 && requiredCount > 0 &&
                    !machineLoads.TrySpend(inputSlot!.Value, ReadString(selectedInput.Value, "qualified_item_id"),
                        requiredCount, available, extras, supply))
                    reasons.Add("load_machine_input_batch_supply_exhausted");
            }

            return reasons.Distinct(StringComparer.Ordinal).ToArray();
        }

        private static bool
            AnvilReforgeUtilityParametersMatch(
                SmallModelAction action,
                JsonElement predictedOutput)
        {
            var utility =
                AnvilReforgeUtilityProjection.Read(
                    predictedOutput);
            return utility.Supported &&
                string.Equals(
                    ReadParameter(
                        action,
                        "anvil_reforge_utility_status"),
                    utility.Status,
                    StringComparison.Ordinal) &&
                string.Equals(
                    ReadParameter(
                        action,
                        "anvil_reforge_utility_metric"),
                    utility.MetricId,
                    StringComparison.Ordinal) &&
                string.Equals(
                    ReadParameter(
                        action,
                        "anvil_reforge_utility_ordering"),
                    utility.Ordering,
                    StringComparison.Ordinal) &&
                UtilityParameterMatches(
                    action,
                    "anvil_reforge_current_utility",
                    utility.CurrentUtility) &&
                UtilityParameterMatches(
                    action,
                    "anvil_reforge_expected_utility",
                    utility.ExpectedUtility) &&
                UtilityParameterMatches(
                    action,
                    "anvil_reforge_expected_utility_delta",
                    utility.ExpectedDelta) &&
                UtilityParameterMatches(
                    action,
                    "anvil_reforge_improvement_probability",
                    utility.ImprovementProbability) &&
                UtilityParameterMatches(
                    action,
                    "anvil_reforge_equal_probability",
                    utility.EqualProbability) &&
                UtilityParameterMatches(
                    action,
                    "anvil_reforge_degradation_probability",
                    utility.DegradationProbability) &&
                string.Equals(
                    ReadParameter(
                        action,
                        "anvil_reforge_decision_class"),
                    utility.DecisionClass,
                    StringComparison.Ordinal);
        }

        private static bool
            AnvilReforgeLoadoutParametersMatch(
                SmallModelAction action,
                SnapshotEnvelope snapshot,
                string outcomeKind)
        {
            var loadout =
                AnvilReforgeLoadoutProjection.Read(
                    snapshot,
                    outcomeKind);
            return loadout.Supported &&
                string.Equals(
                    ReadParameter(
                        action,
                        "anvil_reforge_loadout_status"),
                    loadout.Status,
                    StringComparison.Ordinal) &&
                string.Equals(
                    ReadParameter(
                        action,
                        "anvil_reforge_capability_class"),
                    loadout.CapabilityClass,
                    StringComparison.Ordinal) &&
                string.Equals(
                    ReadParameter(
                        action,
                        "anvil_reforge_kill_credit_policy"),
                    loadout.KillCreditPolicy,
                    StringComparison.Ordinal) &&
                string.Equals(
                    ReadParameter(
                        action,
                        "anvil_reforge_loot_policy"),
                    loadout.LootPolicy,
                    StringComparison.Ordinal) &&
                LoadoutParameterMatches(
                    action,
                    "anvil_reforge_unlocked_slot_count",
                    loadout.UnlockedSlotCount) &&
                LoadoutParameterMatches(
                    action,
                    "anvil_reforge_occupied_slot_count",
                    loadout.OccupiedSlotCount) &&
                LoadoutParameterMatches(
                    action,
                    "anvil_reforge_empty_unlocked_slot_count",
                    loadout.EmptyUnlockedSlotCount) &&
                LoadoutParameterMatches(
                    action,
                    "anvil_reforge_same_type_equipped_count",
                    loadout.SameTypeEquippedCount) &&
                LoadoutParameterMatches(
                    action,
                    "anvil_reforge_other_type_equipped_count",
                    loadout.OtherTypeEquippedCount) &&
                string.Equals(
                    ReadParameter(
                        action,
                        "anvil_reforge_loadout_relation"),
                    loadout.Relation,
                    StringComparison.Ordinal);
        }

        private static bool LoadoutParameterMatches(
            SmallModelAction action,
            string name,
            int expected)
        {
            return string.Equals(
                ReadParameter(action, name),
                expected.ToString(
                    CultureInfo.InvariantCulture),
                StringComparison.Ordinal);
        }

        private static bool UtilityParameterMatches(
            SmallModelAction action,
            string name,
            double expected)
        {
            return string.Equals(
                ReadParameter(action, name),
                AnvilReforgeUtilityProjection.Format(
                    expected),
                StringComparison.Ordinal);
        }

        private static bool MachineUsesIncubatorCompletion(
            JsonElement machine)
        {
            if (ReadBool(machine, "machine_is_incubator") ==
                true)
            {
                return true;
            }

            return machine.TryGetProperty(
                    "machine_data",
                    out var machineData) &&
                machineData.ValueKind == JsonValueKind.Object &&
                ReadBool(machineData, "is_incubator") == true;
        }

        private static bool IncubatorLoadPredictionMatches(
            SmallModelAction action,
            JsonElement input)
        {
            if (!input.TryGetProperty(
                    "predicted_output",
                    out var prediction) ||
                prediction.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            var unreservedSlots = ReadInt(
                prediction,
                "unreserved_hatch_slot_count");
            return
                string.Equals(
                    ReadString(
                        prediction,
                        "training_eligibility_status"),
                    "exact_current_snapshot_probe_supported",
                    StringComparison.Ordinal) &&
                string.Equals(
                    ReadString(
                        prediction,
                        "special_prediction_model_id"),
                    "incubator_animal_hatch.v1",
                    StringComparison.Ordinal) &&
                string.Equals(
                    ReadParameter(
                        action,
                        "machine_special_prediction_model_id"),
                    "incubator_animal_hatch.v1",
                    StringComparison.Ordinal) &&
                unreservedSlots > 0 &&
                ReadIntParameter(
                    action,
                    "incubator_unreserved_hatch_slot_count") ==
                    unreservedSlots &&
                string.Equals(
                    ReadParameter(
                        action,
                        "incubator_hatch_animal_type_id"),
                    ReadString(
                        prediction,
                        "hatch_animal_type_id"),
                    StringComparison.Ordinal) &&
                string.Equals(
                    ReadParameter(
                        action,
                        "incubator_suggested_hatch_name"),
                    ReadString(
                        prediction,
                        "suggested_hatch_name"),
                    StringComparison.Ordinal) &&
                ReadIntParameter(
                    action,
                    "incubator_animal_house_occupant_count") ==
                    ReadInt(
                        prediction,
                        "animal_house_occupant_count") &&
                ReadIntParameter(
                    action,
                    "incubator_animal_house_occupant_limit") ==
                    ReadInt(
                        prediction,
                        "animal_house_occupant_limit");
        }

        private static JsonElement? MachineLoadableInputAt(JsonElement machine, int slotIndex)
        {
            if (!machine.TryGetProperty("loadable_inputs", out var inputs) || inputs.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            foreach (var input in inputs.EnumerateArray())
            {
                if (input.ValueKind == JsonValueKind.Object && ReadInt(input, "slot_index") == slotIndex)
                {
                    return input;
                }
            }

            return null;
        }

    }
}
