using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.OptionRegistry;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Training;

// Recompute from current obligations, not yesterday's inventory slots. This is
// a sale budget, never a physical lease that could block the intended consumer.
internal static class TeacherProductionDemand
{
    internal sealed record Need(string Item, long Quantity, string Source);

    internal static IEnumerable<Need> Read(SnapshotEnvelope snapshot, StrategyCommitmentLedger ledger,
        StorageExpansionDemandResult? storage)
    {
        if (Field(snapshot, "world_progress", "marriage_house") is { } house &&
            ReadNullableInt(house, "farmhouse_upgrade_level") is int level && level is 0 or 1 &&
            ReadStateFieldIntOptional(snapshot, "player", "farmhouse_upgrade_level") == level &&
            ReadNullableInt(house, "days_until_farmhouse_upgrade") is < 0 &&
            ReadStateFieldIntOptional(snapshot, "player", "days_until_farmhouse_upgrade") is < 0 &&
            house.TryGetProperty("house_upgrade", out var quote) &&
            CurrentMarriageHouseStateBuilder.QuoteMatches(quote, level))
        {
            yield return new Need(ReadString(quote, "required_item_id"), ReadInt(quote, "required_item_count"),
                "farmhouse_level_" + (level + 1));
        }

        var buildings = new HashSet<string>(StringComparer.Ordinal);
        foreach (var quest in Rows(snapshot, "quest_building_construction"))
        {
            var type = ReadString(quest, "target_building_type");
            if (type.Length == 0 || ReadBool(quest, "constructed_marker_present") ||
                ReadBool(quest, "matching_under_construction") || ReadNullableInt(quest, "matching_building_count") != 0 ||
                !quest.TryGetProperty("build_materials", out var materials) ||
                materials.ValueKind != JsonValueKind.Array || !buildings.Add(type)) continue;
            foreach (var material in materials.EnumerateArray().Where(m => m.ValueKind == JsonValueKind.Object))
                yield return new Need(ReadString(material, "qualified_item_id"), ReadInt(material, "required_count"),
                    "building_quest:" + type);
        }

        if (storage is { Status: "available", AcquisitionRequired: true })
        {
            var chest = Rows(snapshot, "storage_crafting").Where(r => ReadBool(r, "ordinary_material_storage"))
                .OrderBy(r => CandidateOptionAvailabilityEvaluator.StorageRecipePreference(ReadString(r, "output_qualified_item_id")))
                .ThenBy(r => ReadString(r, "recipe_name"), StringComparer.Ordinal).FirstOrDefault();
            if (chest.ValueKind == JsonValueKind.Object)
                foreach (var need in Ingredients(chest, 1, "ordinary_storage")) yield return need;
        }

        // A learned recipe alone (including first-craft collection) is not a
        // commitment. Respect the existing fleet, crop calendar and build window.
        foreach (var recipe in Rows(snapshot, "machine_crafting"))
        {
            var machine = ReadString(recipe, "output_qualified_item_id");
            if (machine.Length == 0) continue;
            var demand = MachineDemandProjectionEvaluator.Evaluate(snapshot, recipe, ledger);
            if (demand.RequiredAdditionalMachineCount <= 0 ||
                !(demand.PriorityTaskRequired || demand.ProductionCapacityRequired &&
                    (demand.CommitmentIds.Length > 0 || ledger.MachineSupportIntents.Any(i =>
                        i.Status == StrategyCommitmentStatuses.Active && i.Stage == MachineSupportIntentStages.CraftSelected &&
                        i.QualifiedItemId == machine)))) continue;
            var perCraft = Math.Max(1, ReadInt(recipe, "output_count_per_craft", 1));
            var crafts = 1 + (demand.RequiredAdditionalMachineCount - 1) / perCraft;
            foreach (var need in Ingredients(recipe, crafts, demand.DemandClass + ":" + machine)) yield return need;
        }
    }

    private static IEnumerable<Need> Ingredients(JsonElement recipe, int crafts, string source)
    {
        if (!recipe.TryGetProperty("ingredient_rows", out var rows) || rows.ValueKind != JsonValueKind.Array) yield break;
        foreach (var row in rows.EnumerateArray().Where(r => r.ValueKind == JsonValueKind.Object))
        {
            var id = ReadString(row, "requirement_id_or_category");
            // Categories and wildcards are not exact demands for every matching object.
            if (id.Length == 0 || id.StartsWith("-", StringComparison.Ordinal)) continue;
            yield return new Need(id.StartsWith("(", StringComparison.Ordinal) ? id : "(O)" + id,
                (long)crafts * ReadInt(row, "required_count"), source);
        }
    }

    private static IEnumerable<JsonElement> Rows(SnapshotEnvelope snapshot, string field) =>
        Field(snapshot, "player", field) is { } value && value.TryGetProperty("rows", out var rows) &&
        rows.ValueKind == JsonValueKind.Array ? rows.EnumerateArray().Where(r => r.ValueKind == JsonValueKind.Object) :
        Array.Empty<JsonElement>();

    private static JsonElement? Field(SnapshotEnvelope snapshot, string section, string name) =>
        ReadableStatus(ReadStateFieldStatus(snapshot, section, name)) &&
        ReadStateFieldValue(snapshot, section, name) is { ValueKind: JsonValueKind.Object } value ? value : null;
}
