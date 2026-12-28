using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Core.Execution;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.Verifier;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.OptionRegistry
{
    public sealed partial class CandidateOptionAvailabilityEvaluator
    {
        private EventCandidate[] FarmMaintenanceCandidates(SnapshotEnvelope snapshot, FarmInputSupply? supply = null)
        {
            return WateringCandidates(snapshot)
                .Concat(HarvestCropCandidates(snapshot))
                .Concat(HarvestGiantCropCandidates(snapshot))
                .Concat(ApplyFertilizerCandidates(snapshot, supply))
                .Concat(PlantSeedCandidates(snapshot, supply).Select(MaintenancePlanting))
                .ToArray();
        }

        private static EventCandidate MaintenancePlanting(EventCandidate candidate)
        {
            // Both callers own a freshly projected planting candidate.
            candidate.CandidateId = "farm-maintenance:" + candidate.CandidateId;
            candidate.ExpectedEffect = "farm_maintenance_plant_seed=true;" + candidate.ExpectedEffect;
            return candidate;
        }

        private EventCandidate[] ApplyFertilizerCandidates(SnapshotEnvelope snapshot, FarmInputSupply? supply)
        {
            var context = ReadStateFieldValue(snapshot, "current_location", "planting_context");
            if (!context.HasValue ||
                context.Value.ValueKind != JsonValueKind.Object ||
                !context.Value.TryGetProperty("hoe_dirt_tiles", out var tiles) ||
                tiles.ValueKind != JsonValueKind.Array)
            {
                return Array.Empty<EventCandidate>();
            }

            var locationId = ReadStateFieldString(snapshot, "player", "location_id");
            return tiles.EnumerateArray()
                .Where(tile => tile.ValueKind == JsonValueKind.Object &&
                    tile.TryGetProperty("fertilizer_results", out var results) &&
                    results.ValueKind == JsonValueKind.Array)
                .SelectMany(tile => tile.GetProperty("fertilizer_results").EnumerateArray()
                    .Where(result => result.ValueKind == JsonValueKind.Object)
                    .Select(result => FertilizerCandidate(snapshot, locationId, tile, result)))
                .Select(candidate => supply?.Check(candidate) ?? candidate)
                .OrderBy(candidate => candidate.TileY)
                .ThenBy(candidate => candidate.TileX)
                .ThenBy(candidate => candidate.QualifiedItemId, StringComparer.Ordinal)
                .Take(64)
                .ToArray();
        }

        private EventCandidate FertilizerCandidate(
            SnapshotEnvelope snapshot,
            string locationId,
            JsonElement tile,
            JsonElement result)
        {
            var x = ReadInt(tile, "tile_x");
            var y = ReadInt(tile, "tile_y");
            var itemId = ReadString(result, "item_id");
            var qualifiedItemId = ReadString(result, "qualified_item_id");
            var slotIndex = NullableReadInt(result, "slot_index");
            var blockReasons = new List<string>();
            if (ReadBool(result, "hard_rule_allows_application") != true)
            {
                blockReasons.Add("fertilizer_not_allowed_by_transparent_context");
            }
            if (ReadInt(result, "stack") <= 0)
            {
                blockReasons.Add("fertilizer_inventory_item_missing");
            }
            blockReasons.AddRange(CompilerProbeBlockingReasons(snapshot, new OptionAvailabilityCandidate
            {
                OptionId = "executor.apply_fertilizer",
                Parameters = new[]
                {
                    Parameter("target_location", locationId),
                    Parameter("target_tile_x", x.ToString()),
                    Parameter("target_tile_y", y.ToString()),
                    Parameter("item_id", itemId),
                    Parameter("qualified_item_id", qualifiedItemId),
                    Parameter("slot_index", slotIndex?.ToString() ?? string.Empty)
                }
            }));

            return new EventCandidate
            {
                CandidateId = "fertilize:" + locationId + ":" + x + "," + y + ":" + qualifiedItemId,
                Kind = "apply_fertilizer_tile",
                Available = blockReasons.Count == 0,
                LocationId = locationId,
                TileX = x,
                TileY = y,
                ItemId = itemId,
                QualifiedItemId = qualifiedItemId,
                SlotIndex = slotIndex,
                Quantity = 1,
                EstimatedTicks = 60,
                EnergyCost = 0,
                AvailabilityClass = "transparent_native_fertilizer_rule",
                ExpectedEffect = "current_location.planting_context[" + x + "," + y + "].fertilizer_id=" + qualifiedItemId + ";player.inventory[" + slotIndex + "].stack_decreases",
                BlockReasons = blockReasons.Distinct(StringComparer.Ordinal).ToArray(),
                Parameters = new[]
                {
                    Parameter("fertilizer_apply_status", ReadString(result, "apply_status")),
                    Parameter("fertilizer_stack_available", ReadInt(result, "stack").ToString())
                }
            };
        }

        private EventCandidate[] PlantSeedCandidates(SnapshotEnvelope snapshot, FarmInputSupply? supply)
        {
            var context = ReadStateFieldValue(snapshot, "current_location", "planting_context");
            if (!context.HasValue ||
                context.Value.ValueKind != JsonValueKind.Object ||
                !context.Value.TryGetProperty("hoe_dirt_tiles", out var tiles) ||
                tiles.ValueKind != JsonValueKind.Array)
            {
                return Array.Empty<EventCandidate>();
            }

            var locationId = ReadStateFieldString(snapshot, "player", "location_id");
            if (string.IsNullOrWhiteSpace(locationId))
            {
                locationId = ReadString(context.Value, "location_id");
            }

            var cropCatalog = CropCatalogBySeed(snapshot);
            var seedCosts = SeedUnitCosts(snapshot);
            return tiles.EnumerateArray()
                .Where(tile => tile.ValueKind == JsonValueKind.Object && HasNumber(tile, "tile_x") && HasNumber(tile, "tile_y"))
                .SelectMany(tile => PlantSeedCandidatesForTile(snapshot, tile, string.IsNullOrWhiteSpace(locationId) ? "current_location" : locationId, cropCatalog, seedCosts))
                .Select(candidate => supply?.Check(candidate) ?? candidate)
                .GroupBy(candidate => candidate.CandidateId, StringComparer.Ordinal)
                .Select(group => group.FirstOrDefault(candidate => candidate.Available) ?? group.First())
                .OrderBy(candidate => candidate.TileY)
                .ThenBy(candidate => candidate.TileX)
                .ThenBy(candidate => candidate.ItemId, StringComparer.Ordinal)
                .Take(64)
                .ToArray();
        }

        private IEnumerable<EventCandidate> PlantSeedCandidatesForTile(
            SnapshotEnvelope snapshot,
            JsonElement tile,
            string locationId,
            IReadOnlyDictionary<string, CropCatalogEntry> cropCatalog,
            IReadOnlyDictionary<string, int> seedCosts)
        {
            if (!tile.TryGetProperty("seed_results", out var seedResults) ||
                seedResults.ValueKind != JsonValueKind.Array)
            {
                yield break;
            }

            var x = ReadInt(tile, "tile_x");
            var y = ReadInt(tile, "tile_y");
            var hasCrop = ReadBool(tile, "has_crop") == true;
            foreach (var result in seedResults.EnumerateArray().Where(result => result.ValueKind == JsonValueKind.Object))
            {
                var packet = PlantingPacket.Read(snapshot, result);
                var seedId = packet.Id;
                if (string.IsNullOrWhiteSpace(seedId))
                {
                    continue;
                }

                var blockReasons = new List<string>();
                if (hasCrop)
                {
                    blockReasons.Add("plant_seed_target_already_has_crop");
                }

                if (ReadBool(result, "hard_rule_allows_planting") != true)
                {
                    blockReasons.Add("plant_seed_not_allowed_by_transparent_context");
                }

                var seedStack = packet.Stack;
                if (seedStack <= 0)
                {
                    blockReasons.Add("plant_seed_inventory_seed_missing");
                }

                if (seedStack > 0 && !packet.Mature)
                {
                    blockReasons.Add("seed_would_not_mature_before_season_end");
                }

                blockReasons.AddRange(CompilerProbeBlockingReasons(snapshot, new OptionAvailabilityCandidate
                {
                    OptionId = "executor.plant_seed",
                    Parameters = new[]
                    {
                        Parameter("target_tile_x", x.ToString()),
                        Parameter("target_tile_y", y.ToString()),
                        Parameter("seed_id", seedId)
                    }
                }));

                var qualifiedItemId = "(O)" + seedId;
                var adjustedGrowDays = packet.Mixed ? null : NullableReadInt(result, "adjusted_grow_days_with_paddy_if_eligible");
                var daysRemaining = NullableReadInt(result, "days_remaining_in_season");
                CropCatalogEntry crop = default;
                if (!packet.Mixed) cropCatalog.TryGetValue(seedId, out crop);
                var expectedFirstHarvestValue = crop.HarvestUnitSalePrice > 0
                    ? crop.HarvestUnitSalePrice.Value * Math.Max(1, crop.HarvestMinStack ?? 1)
                    : (int?)null;
                var estimatedFirstHarvestQuantity = EstimatedFirstHarvestQuantity(crop);
                var estimatedFirstHarvestValue = crop.HarvestUnitSalePrice > 0 && estimatedFirstHarvestQuantity.HasValue
                    ? crop.HarvestUnitSalePrice.Value * estimatedFirstHarvestQuantity.Value
                    : (double?)null;
                var seedUnitCost = seedCosts.TryGetValue(seedId, out var cost) ? cost : (int?)null;
                var conservativeNetValue = expectedFirstHarvestValue.HasValue && seedUnitCost.HasValue
                    ? expectedFirstHarvestValue.Value - seedUnitCost.Value
                    : (int?)null;
                var estimatedNetValue = estimatedFirstHarvestValue.HasValue && seedUnitCost.HasValue
                    ? estimatedFirstHarvestValue.Value - seedUnitCost.Value
                    : (double?)null;
                var regrowHarvestCount = EstimatedRegrowHarvestCount(crop, adjustedGrowDays, daysRemaining);
                var totalHarvestCount = EstimatedTotalHarvestCount(adjustedGrowDays, daysRemaining, regrowHarvestCount);
                var expectedSeasonHarvestValue = expectedFirstHarvestValue.HasValue && totalHarvestCount.HasValue
                    ? expectedFirstHarvestValue.Value * totalHarvestCount.Value
                    : (int?)null;
                var estimatedSeasonHarvestValue = estimatedFirstHarvestValue.HasValue && totalHarvestCount.HasValue
                    ? estimatedFirstHarvestValue.Value * totalHarvestCount.Value
                    : (double?)null;
                var expectedSeasonHarvestNetValue = expectedSeasonHarvestValue.HasValue && seedUnitCost.HasValue
                    ? expectedSeasonHarvestValue.Value - seedUnitCost.Value
                    : (int?)null;
                var estimatedSeasonHarvestNetValue = estimatedSeasonHarvestValue.HasValue && seedUnitCost.HasValue
                    ? estimatedSeasonHarvestValue.Value - seedUnitCost.Value
                    : (double?)null;
                yield return new EventCandidate
                {
                    CandidateId = "plant:" + locationId + ":" + x + "," + y + ":" + seedId,
                    Kind = "plant_seed_tile",
                    Available = blockReasons.Count == 0,
                    LocationId = locationId,
                    TileX = x,
                    TileY = y,
                    ExpectedEffect = "current_location.planting_context[" + x + "," + y + "].has_crop=true;player.seed_inventory[" + seedId + "].stack_decreases;seed_id=" + seedId +
                        (adjustedGrowDays.HasValue ? ";adjusted_grow_days=" + adjustedGrowDays.Value : string.Empty) +
                        (daysRemaining.HasValue ? ";days_remaining_in_season=" + daysRemaining.Value : string.Empty) +
                        (!string.IsNullOrWhiteSpace(crop.HarvestItemId) ? ";harvest_item_id=" + crop.HarvestItemId : string.Empty) +
                        (!string.IsNullOrWhiteSpace(crop.HarvestItemQualifiedId) ? ";harvest_item_qualified_id=" + crop.HarvestItemQualifiedId : string.Empty) +
                        (crop.HarvestUnitSalePrice.HasValue ? ";harvest_unit_sale_price=" + crop.HarvestUnitSalePrice.Value : string.Empty) +
                        (crop.HarvestMinStack.HasValue ? ";harvest_min_stack=" + crop.HarvestMinStack.Value : string.Empty) +
                        (crop.HarvestMaxStack.HasValue ? ";harvest_max_stack=" + crop.HarvestMaxStack.Value : string.Empty) +
                        (crop.HarvestMaxIncreasePerFarmingLevel.HasValue ? ";harvest_max_increase_per_farming_level=" + FormatNumber(crop.HarvestMaxIncreasePerFarmingLevel.Value) : string.Empty) +
                        (crop.ExtraHarvestChance.HasValue ? ";extra_harvest_chance=" + FormatNumber(crop.ExtraHarvestChance.Value) : string.Empty) +
                        (crop.HarvestMinQuality.HasValue ? ";harvest_min_quality=" + crop.HarvestMinQuality.Value : string.Empty) +
                        (crop.HarvestMaxQuality.HasValue ? ";harvest_max_quality=" + crop.HarvestMaxQuality.Value : string.Empty) +
                        (!string.IsNullOrWhiteSpace(crop.HarvestMethod) ? ";harvest_method=" + crop.HarvestMethod : string.Empty) +
                        (crop.RegrowDays.HasValue ? ";regrow_days=" + crop.RegrowDays.Value : string.Empty) +
                        (expectedFirstHarvestValue.HasValue ? ";expected_first_harvest_value=" + expectedFirstHarvestValue.Value : string.Empty) +
                        (expectedFirstHarvestValue.HasValue ? ";expected_first_harvest_quantity=" + Math.Max(1, crop.HarvestMinStack ?? 1) : string.Empty) +
                        (expectedFirstHarvestValue.HasValue ? ";expected_first_harvest_value_basis=conservative_min_stack_only" : string.Empty) +
                        (estimatedFirstHarvestQuantity.HasValue ? ";estimated_first_harvest_quantity=" + FormatNumber(estimatedFirstHarvestQuantity.Value) : string.Empty) +
                        (estimatedFirstHarvestValue.HasValue ? ";estimated_first_harvest_value=" + FormatNumber(estimatedFirstHarvestValue.Value) : string.Empty) +
                        (estimatedFirstHarvestValue.HasValue ? ";estimated_first_harvest_value_basis=mean_stack_plus_extra_chance_quality0_no_farming_scaling" : string.Empty) +
                        (regrowHarvestCount.HasValue ? ";estimated_regrow_harvest_count=" + regrowHarvestCount.Value : string.Empty) +
                        (totalHarvestCount.HasValue ? ";estimated_total_harvest_count=" + totalHarvestCount.Value : string.Empty) +
                        (expectedSeasonHarvestValue.HasValue ? ";expected_season_harvest_value=" + expectedSeasonHarvestValue.Value : string.Empty) +
                        (estimatedSeasonHarvestValue.HasValue ? ";estimated_season_harvest_value=" + FormatNumber(estimatedSeasonHarvestValue.Value) : string.Empty) +
                        (seedUnitCost.HasValue ? ";seed_unit_cost=" + seedUnitCost.Value : string.Empty) +
                        (conservativeNetValue.HasValue ? ";expected_first_harvest_net_value=" + conservativeNetValue.Value : string.Empty) +
                        (estimatedNetValue.HasValue ? ";estimated_first_harvest_net_value=" + FormatNumber(estimatedNetValue.Value) : string.Empty) +
                        (expectedSeasonHarvestNetValue.HasValue ? ";expected_season_harvest_net_value=" + expectedSeasonHarvestNetValue.Value : string.Empty) +
                        (estimatedSeasonHarvestNetValue.HasValue ? ";estimated_season_harvest_net_value=" + FormatNumber(estimatedSeasonHarvestNetValue.Value) : string.Empty) +
                        (estimatedSeasonHarvestValue.HasValue ? ";season_harvest_value_basis=first_harvest_value_times_transparent_regrow_count_seed_cost_once" : string.Empty) +
                        (regrowHarvestCount.HasValue ? ";regrow_estimate_basis=adjusted_grow_days_days_remaining_regrow_days" : string.Empty) +
                        (estimatedNetValue.HasValue ? ";net_value_basis=transparent_seed_unit_cost_subtracted" : string.Empty),
                    ItemId = seedId,
                    QualifiedItemId = qualifiedItemId,
                    SlotIndex = NullableReadInt(result, "slot_index"),
                    Quantity = seedStack,
                    EstimatedTicks = CropMaintenanceBudgetPolicy.PlantTicksPerTile,
                    EnergyCost = 0,
                    AvailabilityClass = "transparent_planting_context",
                    Parameters = packet.Mixed ? new[]
                    {
                        Parameter("seed_id", seedId),
                        Parameter("inventory_slot_index", ReadInt(result, "slot_index", -1).ToString())
                    } : new[]
                    {
                        Parameter("seed_id", seedId),
                        Parameter("harvest_source_seed_id", seedId),
                        Parameter("harvest_item_id", crop.HarvestItemId),
                        Parameter("harvest_item_qualified_id", crop.HarvestItemQualifiedId),
                        Parameter(
                            "adjusted_grow_days",
                            adjustedGrowDays?.ToString() ?? string.Empty),
                        Parameter(
                            "days_remaining_in_season",
                            daysRemaining?.ToString() ?? string.Empty)
                    },
                    BlockReasons = blockReasons.Distinct(StringComparer.Ordinal).ToArray()
                };
            }
        }

        private static IReadOnlyDictionary<string, int> InventoryStacksByQualifiedId(SnapshotEnvelope snapshot)
        {
            var inventory = ReadStateFieldValue(snapshot, "player", "inventory");
            if (!inventory.HasValue || inventory.Value.ValueKind != JsonValueKind.Array)
            {
                return new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            }

            return inventory.Value.EnumerateArray()
                .Where(item => item.ValueKind == JsonValueKind.Object && ReadBool(item, "is_empty") != true)
                .Select(item => new
                {
                    QualifiedId = NormalizeObjectQualifiedId(ReadString(item, "qualified_item_id"), ReadString(item, "item_id")),
                    Stack = Math.Max(0, ReadInt(item, "stack"))
                })
                .Where(item => !string.IsNullOrWhiteSpace(item.QualifiedId) && item.Stack > 0)
                .GroupBy(item => item.QualifiedId, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(
                    group => group.Key,
                    group => group.Sum(item => item.Stack),
                    StringComparer.OrdinalIgnoreCase);
        }

        private readonly struct CropCatalogEntry
        {
            public CropCatalogEntry(
                string harvestItemId,
                string harvestItemQualifiedId,
                int? harvestUnitSalePrice,
                int? harvestMinStack,
                int? harvestMaxStack,
                double? harvestMaxIncreasePerFarmingLevel,
                double? extraHarvestChance,
                int? harvestMinQuality,
                int? harvestMaxQuality,
                string harvestMethod,
                int? regrowDays)
            {
                HarvestItemId = harvestItemId;
                HarvestItemQualifiedId = harvestItemQualifiedId;
                HarvestUnitSalePrice = harvestUnitSalePrice;
                HarvestMinStack = harvestMinStack;
                HarvestMaxStack = harvestMaxStack;
                HarvestMaxIncreasePerFarmingLevel = harvestMaxIncreasePerFarmingLevel;
                ExtraHarvestChance = extraHarvestChance;
                HarvestMinQuality = harvestMinQuality;
                HarvestMaxQuality = harvestMaxQuality;
                HarvestMethod = harvestMethod;
                RegrowDays = regrowDays;
            }

            public string HarvestItemId { get; }
            public string HarvestItemQualifiedId { get; }
            public int? HarvestUnitSalePrice { get; }
            public int? HarvestMinStack { get; }
            public int? HarvestMaxStack { get; }
            public double? HarvestMaxIncreasePerFarmingLevel { get; }
            public double? ExtraHarvestChance { get; }
            public int? HarvestMinQuality { get; }
            public int? HarvestMaxQuality { get; }
            public string HarvestMethod { get; }
            public int? RegrowDays { get; }
        }

        private static IReadOnlyDictionary<string, CropCatalogEntry> CropCatalogBySeed(SnapshotEnvelope snapshot)
        {
            var cropCatalog = ReadStateFieldValue(snapshot, "farm", "crop_catalog");
            if (!cropCatalog.HasValue || cropCatalog.Value.ValueKind != JsonValueKind.Array)
            {
                return new Dictionary<string, CropCatalogEntry>(StringComparer.Ordinal);
            }

            return cropCatalog.Value.EnumerateArray()
                .Where(item => item.ValueKind == JsonValueKind.Object)
                .GroupBy(item => ReadString(item, "seed_id"), StringComparer.Ordinal)
                .Where(group => !string.IsNullOrWhiteSpace(group.Key))
                .ToDictionary(
                    group => group.Key,
                    group =>
                    {
                        var item = group.First();
                        return new CropCatalogEntry(
                            ReadString(item, "harvest_item_id"),
                            ReadString(item, "harvest_item_qualified_id"),
                            NullableReadInt(item, "harvest_unit_sale_price"),
                            NullableReadInt(item, "harvest_min_stack"),
                            NullableReadInt(item, "harvest_max_stack"),
                            NullableReadDouble(item, "harvest_max_increase_per_farming_level"),
                            NullableReadDouble(item, "extra_harvest_chance"),
                            NullableReadInt(item, "harvest_min_quality"),
                            NullableReadInt(item, "harvest_max_quality"),
                            ReadString(item, "harvest_method"),
                            NullableReadInt(item, "regrow_days"));
                    },
                    StringComparer.Ordinal);
        }

        private static IReadOnlyDictionary<string, int> SeedUnitCosts(SnapshotEnvelope snapshot)
        {
            return ActiveShopSeedUnitCosts(snapshot)
                .Concat(PreviewShopSeedUnitCosts(snapshot))
                .GroupBy(item => item.SeedId, StringComparer.Ordinal)
                .Where(group => !string.IsNullOrWhiteSpace(group.Key))
                .ToDictionary(
                    group => group.Key,
                    group => group.Min(item => item.UnitCost),
                    StringComparer.Ordinal);
        }

        private static IEnumerable<(string SeedId, int UnitCost)> ActiveShopSeedUnitCosts(SnapshotEnvelope snapshot)
        {
            var shopStock = ReadStateFieldValue(snapshot, "menus", "shop_stock");
            if (!shopStock.HasValue ||
                shopStock.Value.ValueKind != JsonValueKind.Object ||
                !shopStock.Value.TryGetProperty("entries", out var entries) ||
                entries.ValueKind != JsonValueKind.Array)
            {
                yield break;
            }

            foreach (var entry in entries.EnumerateArray().Where(entry => entry.ValueKind == JsonValueKind.Object))
            {
                var seedId = ReadString(entry, "item_id");
                var price = ReadInt(entry, "price");
                if (!string.IsNullOrWhiteSpace(seedId) && price > 0)
                {
                    yield return (seedId, price);
                }
            }
        }

        private static IEnumerable<(string SeedId, int UnitCost)> PreviewShopSeedUnitCosts(SnapshotEnvelope snapshot)
        {
            var shops = ReadStateFieldValue(snapshot, "locations", "shops");
            if (!shops.HasValue ||
                shops.Value.ValueKind != JsonValueKind.Object ||
                !shops.Value.TryGetProperty("shops", out var shopArray) ||
                shopArray.ValueKind != JsonValueKind.Array)
            {
                yield break;
            }

            foreach (var shop in shopArray.EnumerateArray().Where(shop => shop.ValueKind == JsonValueKind.Object))
            {
                if (!shop.TryGetProperty("stock_preview", out var preview) ||
                    preview.ValueKind != JsonValueKind.Object ||
                    !preview.TryGetProperty("entries", out var entries) ||
                    entries.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                foreach (var entry in entries.EnumerateArray().Where(entry => entry.ValueKind == JsonValueKind.Object))
                {
                    var seedId = ReadString(entry, "item_id");
                    var price = ReadInt(entry, "price");
                    if (!string.IsNullOrWhiteSpace(seedId) && price > 0)
                    {
                        yield return (seedId, price);
                    }
                }
            }
        }

        private static string FormatNumber(double value)
        {
            return value.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);
        }

        private static double? EstimatedFirstHarvestQuantity(CropCatalogEntry crop)
        {
            if (!crop.HarvestMinStack.HasValue && !crop.HarvestMaxStack.HasValue && !crop.ExtraHarvestChance.HasValue)
            {
                return null;
            }

            var minStack = Math.Max(1, crop.HarvestMinStack ?? 1);
            var maxStack = Math.Max(minStack, crop.HarvestMaxStack ?? minStack);
            var meanStack = (minStack + maxStack) / 2.0;
            var extraChance = Math.Clamp(crop.ExtraHarvestChance ?? 0, 0, 0.9);
            var expectedExtra = extraChance <= 0 ? 0 : extraChance / (1 - extraChance);
            return meanStack + expectedExtra;
        }

        private static int? EstimatedRegrowHarvestCount(CropCatalogEntry crop, int? adjustedGrowDays, int? daysRemaining)
        {
            if (!crop.RegrowDays.HasValue || crop.RegrowDays.Value <= 0 || !adjustedGrowDays.HasValue || !daysRemaining.HasValue)
            {
                return null;
            }

            var remainingAfterFirstHarvest = daysRemaining.Value - adjustedGrowDays.Value;
            if (remainingAfterFirstHarvest < crop.RegrowDays.Value)
            {
                return 0;
            }

            return remainingAfterFirstHarvest / crop.RegrowDays.Value;
        }

        private static int? EstimatedTotalHarvestCount(int? adjustedGrowDays, int? daysRemaining, int? regrowHarvestCount)
        {
            if (!adjustedGrowDays.HasValue || !daysRemaining.HasValue || daysRemaining.Value < adjustedGrowDays.Value)
            {
                return null;
            }

            return 1 + Math.Max(0, regrowHarvestCount ?? 0);
        }

        private EventCandidate[] WateringCandidates(SnapshotEnvelope snapshot)
        {
            var crops = CurrentLocationCropArray(snapshot);
            if (!crops.HasValue || crops.Value.ValueKind != JsonValueKind.Array)
            {
                return Array.Empty<EventCandidate>();
            }

            var locationId = ReadStateFieldString(snapshot, "player", "location_id");
            var finite = WateringRefill.ReadSupply(snapshot, out var left, out _) && left != int.MaxValue;
            var quoteSupply = finite && (left == 0 || WateringRefill.HasSourcesProjection(snapshot));
            return crops.Value.EnumerateArray()
                .Where(crop => crop.ValueKind == JsonValueKind.Object && ReadBool(crop, "needs_watering") == true)
                .Select(crop =>
                {
                    var x = ReadInt(crop, "tile_x");
                    var y = ReadInt(crop, "tile_y");
                    var blockReasons = CompilerProbeBlockingReasons(snapshot, new OptionAvailabilityCandidate
                    {
                        OptionId = "executor.water_crop",
                        Parameters = new[]
                        {
                            Parameter("target_location", locationId),
                            Parameter("target_tile_x", x.ToString()),
                            Parameter("target_tile_y", y.ToString())
                        }
                    });
                    var step = WateringRefill.CreateBudgetStep(locationId, x, y);
                    var ticks = CropMaintenanceBudgetPolicy.WaterToolTicksPerTile;
                    if (finite && left == 0 && blockReasons.Length == 0)
                    {
                        if (!AdjacentWorkApproach.TryBudget(snapshot, [], step, ticks) ||
                            AdjacentWorkApproach.Read(step) is not { RefillWalkTiles: { } refill } quote)
                            blockReasons = ["watering_refill_route_unavailable"];
                        else
                            ticks = AdjacentWorkApproach.Ticks(step.Kind, quote.MovementTileCount, refill);
                    }
                    return new EventCandidate
                    {
                        CandidateId = "water:" + locationId + ":" + x + "," + y,
                        Kind = "water_crop_tile",
                        Available = blockReasons.Length == 0,
                        LocationId = locationId,
                        TileX = x,
                        TileY = y,
                        ExpectedEffect = "current_location.crops[" + x + "," + y + "].needs_watering=false",
                        EstimatedTicks = ticks,
                        Parameters = quoteSupply
                            ? [..step.Parameters, Parameter(WateringRefill.BeforeRefill, left.ToString())] : [],
                        EnergyCost = 2,
                        BlockReasons = blockReasons
                    };
                })
                .ToArray();
        }

        private static EventCandidate[] HarvestCropCandidates(SnapshotEnvelope snapshot)
        {
            return HarvestCropCandidates(snapshot, _ => true);
        }

        private static EventCandidate[] SpringOnionHarvestCandidates(SnapshotEnvelope snapshot)
        {
            return HarvestCropCandidates(snapshot, crop =>
                ActionQueueCompiler.IsSpringOnionGrab(crop) &&
                string.Equals(ReadString(crop, "harvest_experience_skill_id"), "foraging", StringComparison.Ordinal) &&
                NullableReadInt(crop, "harvest_experience_on_success_min") == 3 &&
                NullableReadInt(crop, "harvest_experience_on_success_max") == 3 &&
                string.Equals(ReadString(crop, "harvest_experience_projection_status"), "exact_from_decompiled_native_harvest", StringComparison.Ordinal));
        }

        private static EventCandidate[] HarvestCropCandidates(
            SnapshotEnvelope snapshot,
            Func<JsonElement, bool> sourcePredicate)
        {
            var crops = CurrentLocationCropArray(snapshot);
            if (!crops.HasValue || crops.Value.ValueKind != JsonValueKind.Array)
            {
                return Array.Empty<EventCandidate>();
            }

            var locationId = ReadStateFieldString(snapshot, "player", "location_id");
            var playerX = ReadStateFieldInt(snapshot, "player", "tile_x");
            var playerY = ReadStateFieldInt(snapshot, "player", "tile_y");
            return crops.Value.EnumerateArray()
                .Where(crop =>
                    crop.ValueKind == JsonValueKind.Object &&
                    ReadBool(crop, "ready_for_harvest") == true &&
                    sourcePredicate(crop))
                .Select(crop =>
                {
                    var x = ReadInt(crop, "tile_x");
                    var y = ReadInt(crop, "tile_y");
                    var harvestItemId = ReadString(crop, "harvest_item_id");
                    var harvestQualifiedItemId = ReadString(crop, "harvest_item_qualified_id");
                    var harvestSourceSeedId = ReadString(
                        crop,
                        "harvest_source_seed_id");
                    var harvestItemProjectionStatus = ReadString(crop, "harvest_item_projection_status");
                    var harvestItemCategory = ReadInt(crop, "harvest_item_category");
                    var harvestMethod = ReadString(crop, "harvest_method");
                    var skillId = ReadString(crop, "harvest_experience_skill_id");
                    var skillMinimum = NullableReadInt(crop, "harvest_experience_on_success_min");
                    var skillMaximum = NullableReadInt(crop, "harvest_experience_on_success_max");
                    var skillCondition = ReadString(crop, "harvest_experience_condition");
                    var skillStatus = ReadString(crop, "harvest_experience_projection_status");
                    var forageCrop = ReadBool(crop, "forage_crop") == true;
                    var forageCropId = ReadString(crop, "forage_crop_id");
                    var stand = FindBestStandTile(snapshot, x, y);
                    var routeDistanceTiles = stand is null
                        ? 0
                        : Math.Abs(playerX - stand.X) +
                          Math.Abs(playerY - stand.Y);
                    var effect = "current_location.crops[" + x + "," + y + "].ready_for_harvest=false" +
                        (!string.IsNullOrWhiteSpace(harvestItemId) ? ";harvest_item_id=" + harvestItemId : string.Empty) +
                        (!string.IsNullOrWhiteSpace(harvestQualifiedItemId) ? ";harvest_item_qualified_id=" + harvestQualifiedItemId : string.Empty) +
                        (!string.IsNullOrWhiteSpace(harvestSourceSeedId) ? ";harvest_source_seed_id=" + harvestSourceSeedId : string.Empty) +
                        (!string.IsNullOrWhiteSpace(harvestItemProjectionStatus) ? ";harvest_item_projection_status=" + harvestItemProjectionStatus : string.Empty) +
                        ";harvest_item_category=" + harvestItemCategory +
                        ";forage_crop=" + forageCrop.ToString().ToLowerInvariant() +
                        (!string.IsNullOrWhiteSpace(forageCropId) ? ";forage_crop_id=" + forageCropId : string.Empty) +
                        (!string.IsNullOrWhiteSpace(harvestMethod) ? ";harvest_method=" + harvestMethod : string.Empty) +
                        (!string.IsNullOrWhiteSpace(skillId) ? ";skill_experience_skill_id=" + skillId : string.Empty) +
                        (skillMinimum.HasValue ? ";skill_experience_on_success_min=" + skillMinimum.Value : string.Empty) +
                        (skillMaximum.HasValue ? ";skill_experience_on_success_max=" + skillMaximum.Value : string.Empty) +
                        (!string.IsNullOrWhiteSpace(skillCondition) ? ";skill_experience_condition=" + skillCondition : string.Empty) +
                        (!string.IsNullOrWhiteSpace(skillStatus) ? ";skill_experience_projection_status=" + skillStatus : string.Empty) +
                        ";harvest_executor_status=runtime_verified";
                    var canAccept = !ActionQueueCompiler.IsSpringOnionGrab(crop) ||
                        ActionQueueCompiler.InventoryMayAcceptHarvestYield(snapshot, crop);
                    return new EventCandidate
                    {
                        CandidateId = "harvest:" + locationId + ":" + x + "," + y,
                        Kind = "harvest_crop_tile",
                        Available = canAccept,
                        BlockReasons = canAccept ? [] : ["harvest_crop_inventory_cannot_accept_grab_yield"],
                        LocationId = locationId,
                        TileX = x,
                        TileY = y,
                        ItemId = harvestItemId,
                        QualifiedItemId = harvestQualifiedItemId,
                        Quantity = Math.Max(1, ReadInt(crop, "harvest_min_stack")),
                        ExpectedEffect = effect,
                        EstimatedTicks = CollectionApproachBudget.Ticks(routeDistanceTiles, harvest: true),
                        EnergyCost = 0,
                        AvailabilityClass = "transparent_ready_for_harvest_runtime_verified",
                        Parameters = new[]
                        {
                            Parameter("skill_experience_skill_id", skillId),
                            Parameter("skill_experience_on_success_min", skillMinimum?.ToString() ?? string.Empty),
                            Parameter("skill_experience_on_success_max", skillMaximum?.ToString() ?? string.Empty),
                            Parameter("skill_experience_condition", skillCondition),
                            Parameter("skill_experience_projection_status", skillStatus),
                            Parameter("harvest_method", harvestMethod),
                            Parameter("harvest_item_qualified_id", harvestQualifiedItemId),
                            Parameter("harvest_source_seed_id", harvestSourceSeedId),
                            Parameter("harvest_item_projection_status", harvestItemProjectionStatus),
                            Parameter("harvest_item_category", harvestItemCategory.ToString()),
                            Parameter("forage_crop", forageCrop.ToString().ToLowerInvariant()),
                            Parameter("forage_crop_id", forageCropId),
                            Parameter("harvest_context_tags_json", JsonSerializer.Serialize(ReadStringArray(crop, "harvest_context_tags"))),
                            Parameter(
                                "authoritative_route_sources_json",
                                JsonSerializer.Serialize(ReadArray(
                                    crop,
                                    "harvest_authoritative_route_sources"))),
                            Parameter("target_location", locationId),
                            Parameter("target_tile_x", x.ToString()),
                            Parameter("target_tile_y", y.ToString()),
                            Parameter("stand_tile_x", stand?.X.ToString() ?? string.Empty),
                            Parameter("stand_tile_y", stand?.Y.ToString() ?? string.Empty),
                            Parameter(
                                "route_distance_tiles",
                                routeDistanceTiles.ToString()),
                            Parameter("max_movement_tiles", "512")
                        }
                    };
                })
                .ToArray();
        }

        private static EventCandidate[] HarvestGiantCropCandidates(SnapshotEnvelope snapshot)
        {
            var clumps = ReadStateFieldValue(snapshot, "current_location", "resource_clumps");
            if (!clumps.HasValue || clumps.Value.ValueKind != JsonValueKind.Array)
            {
                return Array.Empty<EventCandidate>();
            }

            var locationId = ReadStateFieldString(snapshot, "player", "location_id");
            return clumps.Value.EnumerateArray()
                .Where(clump => clump.ValueKind == JsonValueKind.Object && ReadBool(clump, "is_giant_crop") == true)
                .Select(clump =>
                {
                    var x = ReadInt(clump, "tile_x");
                    var y = ReadInt(clump, "tile_y");
                    var width = Math.Max(1, ReadInt(clump, "width"));
                    var height = Math.Max(1, ReadInt(clump, "height"));
                    var standSelection = FindBestResourceClumpStandTile(snapshot, x, y, width, height);
                    var standTile = standSelection?.Stand;
                    var hitTile = standSelection?.Hit;
                    var id = ReadString(clump, "giant_crop_id");
                    var health = ReadInt(clump, "health");
                    var hits = Math.Max(1, NullableReadInt(clump, "expected_tool_hits_to_clear") ?? health);
                    var toolSlot = NullableReadInt(clump, "tool_slot_index");
                    var skillId = ReadString(clump, "harvest_experience_skill_id");
                    var skillMinimum = NullableReadInt(clump, "harvest_experience_on_success_min");
                    var skillMaximum = NullableReadInt(clump, "harvest_experience_on_success_max");
                    var skillCondition = ReadString(clump, "harvest_experience_condition");
                    var skillStatus = ReadString(clump, "harvest_experience_projection_status");
                    var outputProjectionStatus = ReadString(clump, "giant_crop_output_projection_status");
                    var guaranteedOutputsJson = ReadString(clump, "giant_crop_guaranteed_outputs_json");
                    var effect = "current_location.resource_clumps[" + x + "," + y + "].is_giant_crop=false" +
                        (!string.IsNullOrWhiteSpace(id) ? ";giant_crop_id=" + id : string.Empty) +
                        (!string.IsNullOrWhiteSpace(outputProjectionStatus) ? ";giant_crop_output_projection_status=" + outputProjectionStatus : string.Empty) +
                        ";required_tool=axe" +
                        ";resource_clump_health=" + health +
                        (!string.IsNullOrWhiteSpace(skillId) ? ";skill_experience_skill_id=" + skillId : string.Empty) +
                        (skillMinimum.HasValue ? ";skill_experience_on_success_min=" + skillMinimum.Value : string.Empty) +
                        (skillMaximum.HasValue ? ";skill_experience_on_success_max=" + skillMaximum.Value : string.Empty) +
                        (!string.IsNullOrWhiteSpace(skillCondition) ? ";skill_experience_condition=" + skillCondition : string.Empty) +
                        (!string.IsNullOrWhiteSpace(skillStatus) ? ";skill_experience_projection_status=" + skillStatus : string.Empty) +
                        ";harvest_giant_crop_executor_status=runtime_verified";
                    var blockReasons = new List<string>();
                    if (standTile is null || hitTile is null)
                    {
                        blockReasons.Add("harvest_giant_crop_no_reachable_perimeter_tile");
                    }
                    if (!toolSlot.HasValue)
                    {
                        blockReasons.Add("harvest_giant_crop_axe_missing");
                    }
                    return new EventCandidate
                    {
                        CandidateId = "harvest-giant-crop:" + locationId + ":" + x + "," + y,
                        Kind = "harvest_giant_crop_tile",
                        Available = blockReasons.Count == 0,
                        LocationId = locationId,
                        TileX = hitTile?.X ?? x,
                        TileY = hitTile?.Y ?? y,
                        ExpectedEffect = effect,
                        EstimatedTicks = Math.Max(
                            60,
                            (standTile?.Distance ?? 0) * 60 + hits * 60),
                        EnergyCost = hits * 2,
                        AvailabilityClass = "transparent_giant_crop_resource_clump_runtime_verified",
                        BlockReasons = blockReasons.ToArray(),
                        Parameters = new[]
                        {
                            Parameter("stand_tile_x", standTile?.X.ToString() ?? string.Empty),
                            Parameter("stand_tile_y", standTile?.Y.ToString() ?? string.Empty),
                            Parameter("route_distance_tiles", standTile?.Distance.ToString() ?? string.Empty),
                            Parameter("resource_clump_tile_x", x.ToString()),
                            Parameter("resource_clump_tile_y", y.ToString()),
                            Parameter("resource_clump_width", width.ToString()),
                            Parameter("resource_clump_height", height.ToString()),
                            Parameter("resource_clump_parent_sheet_index", ReadInt(clump, "parent_sheet_index").ToString()),
                            Parameter("target_runtime_type", ReadString(clump, "runtime_type")),
                            Parameter("tool_slot_index", toolSlot?.ToString() ?? string.Empty),
                            Parameter("required_tool_kind", "axe"),
                            Parameter("max_tool_swings", hits.ToString()),
                            Parameter("max_movement_tiles", "512"),
                            Parameter("skill_experience_skill_id", skillId),
                            Parameter("skill_experience_on_success_min", skillMinimum?.ToString() ?? string.Empty),
                            Parameter("skill_experience_on_success_max", skillMaximum?.ToString() ?? string.Empty),
                            Parameter("skill_experience_condition", skillCondition),
                            Parameter("skill_experience_projection_status", skillStatus),
                            Parameter("giant_crop_guaranteed_outputs_json", guaranteedOutputsJson),
                            Parameter("giant_crop_output_projection_status", outputProjectionStatus)
                        }
                    };
                })
                .ToArray();
        }

        private static JsonElement? CurrentLocationCropArray(SnapshotEnvelope snapshot)
        {
            var current = ReadStateFieldValue(snapshot, "current_location", "crops");
            return current.HasValue && current.Value.ValueKind == JsonValueKind.Array ? current : null;
        }

        private EventCandidate[] ClearFarmResourceClumpCandidates(SnapshotEnvelope snapshot)
        {
            var clumps = ReadStateFieldValue(snapshot, "farm", "resource_clumps");
            if (!clumps.HasValue || clumps.Value.ValueKind != JsonValueKind.Array)
            {
                return Array.Empty<EventCandidate>();
            }

            return clumps.Value.EnumerateArray()
                .Where(clump => clump.ValueKind == JsonValueKind.Object &&
                    ReadString(clump, "clear_kind") is "resource_stump" or "hollow_log")
                .Select(clump =>
                {
                    var x = ReadInt(clump, "tile_x");
                    var y = ReadInt(clump, "tile_y");
                    var clearKind = ReadString(clump, "clear_kind");
                    var status = ReadString(clump, "clear_obstacle_executor_status");
                    var hits = Math.Max(1, ReadInt(clump, "expected_tool_hits_to_clear"));
                    var width = Math.Max(1, ReadInt(clump, "width"));
                    var height = Math.Max(1, ReadInt(clump, "height"));
                    var standSelection = FindBestResourceClumpStandTile(snapshot, x, y, width, height);
                    var standTile = standSelection?.Stand;
                    var hitTile = standSelection?.Hit;
                    var skillId = ReadString(clump, "harvest_experience_skill_id");
                    var skillMinimum = NullableReadInt(clump, "harvest_experience_on_success_min");
                    var skillMaximum = NullableReadInt(clump, "harvest_experience_on_success_max");
                    var skillCondition = ReadString(clump, "harvest_experience_condition");
                    var skillStatus = ReadString(clump, "harvest_experience_projection_status");
                    var expectedOutputs = ReadString(clump, "clear_expected_output_items_json");
                    var outputStatus = ReadString(clump, "clear_output_projection_status");
                    var outputNativeContract = ReadString(clump, "clear_output_native_contract");
                    var executionParameters = new[]
                    {
                        Parameter("target_location", "Farm"),
                        Parameter("target_tile_x", (hitTile?.X ?? x).ToString()),
                        Parameter("target_tile_y", (hitTile?.Y ?? y).ToString()),
                        Parameter("stand_tile_x", (standTile?.X ?? x).ToString()),
                        Parameter("stand_tile_y", (standTile?.Y ?? y).ToString()),
                        Parameter("route_distance_tiles", standTile?.Distance.ToString() ?? string.Empty),
                        Parameter("resource_clump_tile_x", x.ToString()),
                        Parameter("resource_clump_tile_y", y.ToString()),
                        Parameter("resource_clump_width", width.ToString()),
                        Parameter("resource_clump_height", height.ToString()),
                        Parameter("resource_clump_parent_sheet_index", ReadInt(clump, "parent_sheet_index").ToString()),
                        Parameter("tool_slot_index", ReadInt(clump, "tool_slot_index").ToString()),
                        Parameter("required_tool_kind", "axe"),
                        Parameter("max_tool_swings", hits.ToString()),
                        Parameter("expected_output_items_json", expectedOutputs),
                        Parameter("clear_output_projection_status", outputStatus),
                        Parameter("clear_output_native_contract", outputNativeContract)
                    };
                    var blockReasons = CompilerProbeBlockingReasons(snapshot, new OptionAvailabilityCandidate
                    {
                        OptionId = "executor.break_farm_resource_clump",
                        Parameters = executionParameters
                    }).ToList();
                    if (!string.Equals(status, "ready", StringComparison.Ordinal))
                    {
                        blockReasons.Add(string.IsNullOrWhiteSpace(status) ? "resource_clump_clear_projection_unavailable" : status);
                    }
                    if (standTile is null)
                    {
                        blockReasons.Add("resource_clump_no_adjacent_route_stand_tile");
                    }
                    if (!string.Equals(
                            outputStatus,
                            "exact_vanilla_conservative_minimum",
                            StringComparison.Ordinal) ||
                        string.IsNullOrWhiteSpace(expectedOutputs) ||
                        string.IsNullOrWhiteSpace(outputNativeContract))
                    {
                        blockReasons.Add("resource_clump_clear_output_projection_unavailable");
                    }

                    var distance = standTile is null
                        ? 0
                        : standTile.Distance;
                    var effect = (standTile is not null ? "resource_clump_stand_tile=" + standTile.X + "," + standTile.Y + ";" : string.Empty) +
                        (hitTile is not null ? "resource_clump_hit_tile=" + hitTile.X + "," + hitTile.Y + ";" : string.Empty) +
                        "farm.resource_clumps[" + x + "," + y + "].present=false" +
                        ";clear_kind=" + clearKind +
                        ";resource_clump_tile=" + x + "," + y +
                        ";resource_clump_width=" + width +
                        ";resource_clump_height=" + height +
                        ";resource_clump_parent_sheet_index=" + ReadInt(clump, "parent_sheet_index") +
                        ";max_tool_swings=" + hits +
                        ";max_movement_tiles=512" +
                        ";tool_slot_index=" + ReadInt(clump, "tool_slot_index") +
                        ";required_tool_kind=axe" +
                        ";expected_output_items_json=" + expectedOutputs +
                        ";clear_output_projection_status=" + outputStatus +
                        ";clear_output_native_contract=" + outputNativeContract +
                        SkillExperienceEffect(clump);
                    return new EventCandidate
                    {
                        CandidateId = "clear-resource-clump:Farm:" + x + "," + y + ":" + clearKind,
                        Kind = "clear_farm_resource_clump",
                        Available = blockReasons.Count == 0,
                        LocationId = "Farm",
                        TileX = x,
                        TileY = y,
                        ExpectedEffect = effect,
                        EstimatedTicks = Math.Max(60, distance * 60 + hits * 60),
                        EnergyCost = hits * 2,
                        AvailabilityClass = "transparent_farm_resource_clump",
                        BlockReasons = blockReasons.Distinct(StringComparer.Ordinal).ToArray(),
                        Parameters = executionParameters.Concat(new[]
                        {
                            Parameter("skill_experience_skill_id", skillId),
                            Parameter("skill_experience_on_success_min", skillMinimum?.ToString() ?? string.Empty),
                            Parameter("skill_experience_on_success_max", skillMaximum?.ToString() ?? string.Empty),
                            Parameter("skill_experience_condition", skillCondition),
                            Parameter("skill_experience_projection_status", skillStatus)
                        }).ToArray()
                    };
                })
                .ToArray();
        }

        private static ResourceClumpStandSelection? FindBestResourceClumpStandTile(
            SnapshotEnvelope snapshot,
            int anchorX,
            int anchorY,
            int width,
            int height)
        {
            var candidates = new List<ResourceClumpStandSelection>();
            for (var offsetX = 0; offsetX < width; offsetX++)
            {
                candidates.Add(new ResourceClumpStandSelection(
                    new CandidateTile(anchorX + offsetX, anchorY - 1),
                    new CandidateTile(anchorX + offsetX, anchorY)));
                candidates.Add(new ResourceClumpStandSelection(
                    new CandidateTile(anchorX + offsetX, anchorY + height),
                    new CandidateTile(anchorX + offsetX, anchorY + height - 1)));
            }
            for (var offsetY = 0; offsetY < height; offsetY++)
            {
                candidates.Add(new ResourceClumpStandSelection(
                    new CandidateTile(anchorX - 1, anchorY + offsetY),
                    new CandidateTile(anchorX, anchorY + offsetY)));
                candidates.Add(new ResourceClumpStandSelection(
                    new CandidateTile(anchorX + width, anchorY + offsetY),
                    new CandidateTile(anchorX + width - 1, anchorY + offsetY)));
            }

            return candidates
                .Select(candidate => new
                {
                    Candidate = candidate,
                    Distance = CurrentRouteDistance(
                        snapshot,
                        candidate.Stand.X,
                        candidate.Stand.Y)
                })
                .Where(value => value.Distance.HasValue)
                .OrderBy(value => value.Distance)
                .ThenBy(value => value.Candidate.Stand.Y)
                .ThenBy(value => value.Candidate.Stand.X)
                .Select(value => new ResourceClumpStandSelection(
                    new CandidateTile(
                        value.Candidate.Stand.X,
                        value.Candidate.Stand.Y,
                        value.Distance!.Value),
                    value.Candidate.Hit))
                .FirstOrDefault();
        }

        private sealed class ResourceClumpStandSelection
        {
            public ResourceClumpStandSelection(CandidateTile stand, CandidateTile hit)
            {
                Stand = stand;
                Hit = hit;
            }

            public CandidateTile Stand { get; }

            public CandidateTile Hit { get; }
        }

        private static EventCandidate[] PickupDebrisCandidates(SnapshotEnvelope snapshot) =>
            ReadPickupDebris(snapshot, bindIndex: false);

        private static EventCandidate[] ReadPickupDebris(SnapshotEnvelope snapshot, bool bindIndex,
            Func<JsonElement, int, int, bool>? includeTile = null)
        {
            var locationId = ReadStateFieldString(snapshot, "player", "location_id");
            var debris = ReadStateFieldValue(snapshot, "current_location", "debris");
            if ((!debris.HasValue || debris.Value.ValueKind != JsonValueKind.Array) &&
                string.Equals(locationId, "Farm", StringComparison.OrdinalIgnoreCase))
            {
                debris = ReadStateFieldValue(snapshot, "farm", "debris");
            }
            if (!debris.HasValue || debris.Value.ValueKind != JsonValueKind.Array)
            {
                return Array.Empty<EventCandidate>();
            }

            var playerX = ReadStateFieldInt(snapshot, "player", "tile_x");
            var playerY = ReadStateFieldInt(snapshot, "player", "tile_y");
            var routes = new Lazy<Func<int, int, int>?>(() => DebrisDistances(snapshot));
            if (bindIndex && routes.Value is null) return Array.Empty<EventCandidate>();

            // Chunks are alternative destinations for one physical group. Keep the
            // first on ties and retain the legacy quest projection on sparse maps.
            (int X, int Y, int Distance)? SelectTile(JsonElement item)
            {
                if (!item.TryGetProperty("chunks", out var chunks) || chunks.ValueKind != JsonValueKind.Array)
                    return null;
                var steps = bindIndex || chunks.GetArrayLength() > 1 ? routes.Value : null;
                (int X, int Y, int Distance)? best = null;
                foreach (var chunk in chunks.EnumerateArray())
                {
                    if (chunk.ValueKind != JsonValueKind.Object ||
                        ReadIntOptional(chunk, "tile_x") is not int x || ReadIntOptional(chunk, "tile_y") is not int y ||
                        includeTile?.Invoke(item, x, y) == false) continue;
                    if (steps is null) return (x, y, Math.Abs(playerX - x) + Math.Abs(playerY - y));
                    var distance = steps(x, y);
                    if (distance >= 0 && (best is null || distance < best.Value.Distance))
                        best = (x, y, distance);
                }
                return best;
            }

            return debris.Value.EnumerateArray()
                .Where((item, i) => item.ValueKind == JsonValueKind.Object &&
                    (!bindIndex || ReadIntOptional(item, "debris_index") == i))
                .Select(item =>
                {
                    var index = ReadInt(item, "debris_index");
                    var tile = SelectTile(item);
                    var qualifiedItemId = ReadString(item, "qualified_item_id");
                    var itemId = ReadString(item, "item_id");
                    var itemQuality = ReadInt(item, "item_quality");
                    var contextTags = item.TryGetProperty("item", out var itemState) &&
                        itemState.ValueKind == JsonValueKind.Object
                            ? ReadStringArray(itemState, "context_tags")
                            : Array.Empty<string>();
                    var blockReasons = new List<string>();
                    if (tile is null)
                    {
                        blockReasons.Add("pickup_debris_no_chunk_tile");
                    }

                    if (string.IsNullOrWhiteSpace(qualifiedItemId) && string.IsNullOrWhiteSpace(itemId))
                    {
                        blockReasons.Add("pickup_debris_item_id_unavailable");
                    }

                    if (!PickupInventoryCapacity.MayAcceptItem(snapshot, qualifiedItemId, itemId, ReadInt(item, "item_quality")))
                    {
                        blockReasons.Add("pickup_debris_inventory_cannot_accept_item");
                    }

                    var x = tile?.X ?? 0;
                    var y = tile?.Y ?? 0;
                    var distance = tile?.Distance ?? 0;
                    return new EventCandidate
                    {
                        CandidateId = "pickup-debris:" + locationId + ":" + index + ":" + x + "," + y + ":" + (string.IsNullOrWhiteSpace(qualifiedItemId) ? itemId : qualifiedItemId),
                        Kind = "pickup_debris_item",
                        Available = blockReasons.Count == 0,
                        LocationId = locationId,
                        TileX = tile?.X,
                        TileY = tile?.Y,
                        ExpectedEffect = "current_location.debris[" + index + "].chunk_count_decreases_or_removed=true" +
                            (!string.IsNullOrWhiteSpace(qualifiedItemId) ? ";qualified_item_id=" + qualifiedItemId : string.Empty) +
                            (!string.IsNullOrWhiteSpace(itemId) ? ";item_id=" + itemId : string.Empty) +
                            ";debris_index=" + index +
                            ";pickup_executor_status=runtime_collect",
                        ItemId = itemId,
                        QualifiedItemId = qualifiedItemId,
                        Quantity = Math.Max(1, ReadInt(item, "chunk_count")),
                        EstimatedTicks = Math.Max(60, distance * 60 + 30),
                        EnergyCost = 0,
                        AvailabilityClass = "transparent_current_location_debris_runtime_collect",
                        BlockReasons = blockReasons.Distinct(StringComparer.Ordinal).ToArray(),
                        Parameters = new[]
                        {
                            Parameter("debris_context_tags_json", JsonSerializer.Serialize(contextTags)),
                            Parameter("item_quality", itemQuality.ToString())
                        }.Concat(bindIndex ? new[] { Parameter("debris_index", index.ToString()) } :
                            Array.Empty<SmallModelActionParameter>()).ToArray()
                    };
                })
                .OrderBy(candidate => candidate.TileY ?? int.MaxValue)
                .ThenBy(candidate => candidate.TileX ?? int.MaxValue)
                .ThenBy(candidate => candidate.CandidateId, StringComparer.Ordinal)
                .ToArray();
        }

    }
}
