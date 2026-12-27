using System;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.Plans;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Goals;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;
using StardewAI.Core.Verifier;
using StardewAI.Core.WorldModel;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Execution
{
    public sealed partial class ActionQueueCompiler
    {
        private static int EstimateToolActionTicks(SnapshotEnvelope snapshot, int targetX, int targetY)
        {
            var playerX = ReadStateFieldIntOptional(snapshot, "player", "tile_x");
            var playerY = ReadStateFieldIntOptional(snapshot, "player", "tile_y");
            var routeTiles = playerX.HasValue && playerY.HasValue
                ? Math.Max(0, Math.Abs(playerX.Value - targetX) +
                    Math.Abs(playerY.Value - targetY) - 1)
                : 1;
            return CropMaintenanceBudgetPolicy.MovementTicks(routeTiles) +
                CropMaintenanceBudgetPolicy.WaterToolTicksPerTile;
        }

        private static JsonElement? ReadCropArray(SnapshotEnvelope snapshot)
        {
            if (snapshot.State.TryGetValue("current_location", out var currentLocation) &&
                currentLocation.ValueKind == JsonValueKind.Object &&
                currentLocation.TryGetProperty("crops", out var currentCropsField) &&
                currentCropsField.TryGetProperty("value", out var currentCrops) &&
                currentCrops.ValueKind == JsonValueKind.Array)
            {
                return currentCrops;
            }

            return null;
        }

        private static bool PlantingContextAllows(SnapshotEnvelope snapshot, int targetX, int targetY, string seedId, int? slot)
        {
            var context = ReadStateFieldValue(snapshot, "current_location", "planting_context");
            if (!context.HasValue ||
                context.Value.ValueKind != JsonValueKind.Object ||
                !context.Value.TryGetProperty("hoe_dirt_tiles", out var tiles) ||
                tiles.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            foreach (var tile in tiles.EnumerateArray())
            {
                if (tile.ValueKind != JsonValueKind.Object ||
                    ReadInt(tile, "tile_x") != targetX ||
                    ReadInt(tile, "tile_y") != targetY ||
                    ReadBool(tile, "has_crop") == true ||
                    !tile.TryGetProperty("seed_results", out var seedResults) ||
                    seedResults.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                foreach (var result in seedResults.EnumerateArray())
                {
                    if (result.ValueKind != JsonValueKind.Object || ReadBool(result, "hard_rule_allows_planting") != true)
                        continue;
                    var resultSlot = NullableReadInt(result, "slot_index");
                    if (resultSlot.HasValue && slot.HasValue && resultSlot != slot) continue;
                    if (!resultSlot.HasValue && !MixedSeedOutcomes.IsMixed(seedId))
                    {
                        if (ReadString(result, "seed_id") == seedId) return true;
                        continue;
                    }
                    var packet = Infrastructure.PlantingPacket.Read(snapshot, result);
                    if (packet.Id == seedId && packet.Stack > 0 && (!packet.Mixed || packet.Mature))
                        return true;
                }
            }

            return false;
        }

        internal static bool IsSpringOnionGrab(JsonElement crop) =>
            ReadBool(crop, "forage_crop") == true &&
            ReadString(crop, "forage_crop_id") == "1" &&
            ReadString(crop, "harvest_item_id") == "399" &&
            ReadString(crop, "harvest_item_qualified_id") == SpringOnionHarvestPolicy.QualifiedItemId &&
            ReadString(crop, "harvest_item_projection_status") == SpringOnionHarvestPolicy.Projection &&
            ReadString(crop, "harvest_method") == "Grab";

        internal static bool InventoryMayAcceptHarvestYield(SnapshotEnvelope snapshot, JsonElement crop)
        {
            var harvestItemId = ReadString(crop, "harvest_item_id");
            if (string.IsNullOrWhiteSpace(harvestItemId)) return true;

            var capacity = ReadStateFieldValue(snapshot, "player", "inventory_capacity");
            if (capacity is { ValueKind: JsonValueKind.Object } &&
                (ReadBool(capacity.Value, "has_empty_slot") == true || ReadInt(capacity.Value, "empty_slots") > 0))
                return true;

            var inventory = ReadStateFieldValue(snapshot, "player", "inventory");
            if (inventory is not { ValueKind: JsonValueKind.Array }) return false;

            var springOnion = IsSpringOnionGrab(crop);
            var qualifiedHarvestId = harvestItemId.StartsWith("(O)", StringComparison.OrdinalIgnoreCase)
                ? harvestItemId
                : "(O)" + harvestItemId;
            bool Fits(int quality)
            {
                foreach (var item in inventory.Value.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    var id = ReadString(item, "qualified_item_id");
                    if (ReadBool(item, "is_empty") == true || !springOnion && string.IsNullOrWhiteSpace(id))
                        return true;
                    if (string.Equals(id, qualifiedHarvestId, StringComparison.OrdinalIgnoreCase) &&
                        ReadInt(item, "quality", springOnion ? -1 : 0) == quality &&
                        (!springOnion || ReadInt(item, "stack") > 0) &&
                        ReadInt(item, "stack") < ReadInt(item, "maximum_stack_size"))
                        return true;
                }
                return false;
            }

            if (!springOnion) return Fits(0);

            var (profession, skillLevel) = SpringOnionSkills(snapshot);
            return SpringOnionHarvestPolicy.CanAccept(profession, skillLevel, Fits);
        }

        internal static (bool? Botanist, int? Level) SpringOnionSkills(SnapshotEnvelope snapshot)
        {
            bool? botanist = null;
            int? level = null;
            if (ReadableStatus(ReadStateFieldStatus(snapshot, "player", "skills_detail")) &&
                ReadStateFieldValue(snapshot, "player", "skills_detail") is { ValueKind: JsonValueKind.Object } detail)
            {
                if (detail.TryGetProperty("profession_ids", out var ids) && ids.ValueKind == JsonValueKind.Array &&
                    ids.EnumerateArray().All(id => id.ValueKind == JsonValueKind.Number && id.TryGetInt32(out _)))
                    botanist = ids.EnumerateArray().Any(id => id.GetInt32() == SpringOnionHarvestPolicy.Botanist);
                if (detail.TryGetProperty("skills", out var skills) && skills.ValueKind == JsonValueKind.Array)
                {
                    foreach (var skill in skills.EnumerateArray())
                    {
                        if (skill.ValueKind != JsonValueKind.Object || ReadString(skill, "skill_id") != "foraging") continue;
                        level = NullableReadInt(skill, "effective_level");
                        break;
                    }
                }
            }
            return (botanist, level);
        }

        private static JsonElement? HarvestCropAt(SnapshotEnvelope snapshot, int targetX, int targetY)
        {
            var crops = ReadCropArray(snapshot);
            if (!crops.HasValue)
            {
                return null;
            }

            foreach (var crop in crops.Value.EnumerateArray())
            {
                if (crop.ValueKind == JsonValueKind.Object &&
                    ReadInt(crop, "tile_x") == targetX &&
                    ReadInt(crop, "tile_y") == targetY)
                {
                    return crop;
                }
            }

            return null;
        }

        private static JsonElement? GiantCropResourceClumpAt(SnapshotEnvelope snapshot, int targetX, int targetY)
        {
            var clumps = ReadStateFieldValue(snapshot, "current_location", "resource_clumps");
            if (!clumps.HasValue || clumps.Value.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            foreach (var clump in clumps.Value.EnumerateArray())
            {
                if (clump.ValueKind != JsonValueKind.Object ||
                    ReadBool(clump, "is_giant_crop") != true)
                {
                    continue;
                }

                var x = ReadInt(clump, "tile_x");
                var y = ReadInt(clump, "tile_y");
                var width = Math.Max(1, ReadInt(clump, "width"));
                var height = Math.Max(1, ReadInt(clump, "height"));
                if (targetX >= x && targetX < x + width &&
                    targetY >= y && targetY < y + height)
                {
                    return clump;
                }
            }

            return null;
        }

    }
}
