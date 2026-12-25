using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Execution;

public sealed partial class ActionQueueCompiler
{
    // Generic clearing and native acquisition share the axe work, not the
    // acquisition prerequisites or loot. The bridge already includes the stump.
    internal static int? TreeClearanceEnergy(JsonElement tree, bool acquisition = false)
    {
        var hitField = acquisition ? "tree_chop_expected_tool_swings" : "expected_axe_hits_to_clear";
        if (NullableReadInt(tree, hitField) is not int hits || hits is < 1 or > 64 ||
            !acquisition && NullableReadInt(tree, "tree_chop_expected_tool_swings") is int quoted && quoted != hits ||
            NullableReadDouble(tree, "tree_chop_energy_cost") is not double total ||
            !double.IsFinite(total) || total < 0 || total > int.MaxValue ||
            ReadBool(tree, "tree_chop_axe_is_efficient") && total != 0)
            return null;

        if (tree.TryGetProperty("tree_chop_energy_per_swing", out _) &&
            (NullableReadDouble(tree, "tree_chop_energy_per_swing") is not double perSwing ||
             !double.IsFinite(perSwing) || perSwing < 0 || Math.Abs(total - perSwing * hits) > 1e-6))
            return null;
        return (int)Math.Ceiling(total);
    }

    internal static SmallModelActionParameter[] TreeClearanceToolParameters(JsonElement tree) =>
        NullableReadInt(tree, "tree_chop_tool_slot_index") is int slot && slot >= 0
            ? new[] { Parameter("tool_slot_index", slot.ToString()), Parameter("required_tool_kind", "axe") }
            : Array.Empty<SmallModelActionParameter>();

    private static void ValidateTreeWorkEnergy(SmallModelAction action, SnapshotEnvelope snapshot,
        JsonElement tree, ICollection<string> reasons, bool acquisition)
    {
        if (TreeClearanceEnergy(tree, acquisition) is not int cost)
        {
            reasons.Add("tree_clear_energy_projection_unavailable");
            return;
        }
        // Ready requires positive live stamina even when the daily debit is zero.
        var energy = ReadStateFieldDoubleOptional(snapshot, "player", "energy");
        if (energy is not > 0 || !double.IsFinite(energy.Value) || energy < cost)
            reasons.Add(acquisition ? "insufficient_energy_for_wild_tree_chop" : "insufficient_energy_for_clear_obstacle");
        if (ReadParameter(action, "budget.candidate_energy_cost") is not null &&
            ReadIntParameter(action, "budget.candidate_energy_cost") != cost ||
            ReadParameter(action, "route_repair_energy_cost") is not null &&
            ReadIntParameter(action, "route_repair_energy_cost") != cost ||
            ReadIntParameter(action, "budget.remaining_energy_before") is int remaining && remaining < cost)
            reasons.Add("tree_clear_energy_budget_drifted");
    }

    private static void ValidateTreeClearanceAxe(SmallModelAction action, SnapshotEnvelope snapshot,
        JsonElement tree, ICollection<string> reasons)
    {
        var slot = NullableReadInt(tree, "tree_chop_tool_slot_index");
        if (slot is null or < 0 || ReadString(tree, "tree_chop_required_tool_kind") != "axe" ||
            !TryReadOrdinaryClearanceTools(snapshot, out var tools) ||
            !tools.Any(tool => tool.Kind == "axe" && tool.SlotIndex == slot) ||
            (ReadParameter(action, "tool_slot_index") is not null
                ? ReadIntParameter(action, "tool_slot_index") != slot
                : tools.Any(tool => tool.Kind == "axe" && tool.SlotIndex < slot)) ||
            ReadParameter(action, "required_tool_kind") is string kind && kind != "axe")
        {
            reasons.Add("tree_clear_axe_slot_drifted");
            return;
        }
        var axe = ReadStateFieldValue(snapshot, "player", "inventory")!.Value.EnumerateArray()
            .First(item => NullableReadInt(item, "slot_index") == slot);
        var id = ReadString(axe, "qualified_item_id");
        var projectedId = ReadString(tree, "tree_chop_axe_qualified_item_id");
        if (projectedId.Length > 0 && projectedId != id ||
            NullableReadInt(tree, "best_axe_upgrade_level") is int level &&
            (NullableReadInt(tree, "tree_chop_axe_upgrade_level") is int quoted && quoted != level ||
             NullableReadInt(axe, "upgrade_level") is int actual && actual != level))
            reasons.Add("tree_clear_axe_projection_drifted");
    }

    private static string? OrdinaryClearanceToolBlockReason(
        SmallModelAction action, SnapshotEnvelope snapshot, string clearKind)
    {
        if (!TryReadOrdinaryClearanceTools(snapshot, out var tools))
            return "clear_obstacle_inventory_projection_unavailable";

        var compatible = tools.Where(tool => clearKind == "weeds" || tool.Kind == "pickaxe").ToArray();
        if (compatible.Length == 0)
            return "clear_obstacle_matching_tool_missing:" + clearKind;

        var requestedSlot = ReadParameter(action, "tool_slot_index");
        if (requestedSlot is not null)
        {
            if (!int.TryParse(requestedSlot, out var slot) ||
                !compatible.Any(tool => tool.SlotIndex == slot))
                return "clear_obstacle_tool_slot_incompatible";
            compatible = compatible.Where(tool => tool.SlotIndex == slot).ToArray();
        }
        var requestedKind = ReadParameter(action, "required_tool_kind");
        return requestedKind is not null && !compatible.Any(tool => tool.Kind == requestedKind)
            ? "clear_obstacle_required_tool_kind_incompatible"
            : null;
    }

    private static NativeOrdinaryClearanceTool? SelectOrdinaryClearanceTool(
        SnapshotEnvelope snapshot, string clearKind)
    {
        if (clearKind is not ("weeds" or "stone") ||
            !TryReadOrdinaryClearanceTools(snapshot, out var tools))
            return null;
        return tools.Where(tool => clearKind == "weeds" || tool.Kind == "pickaxe")
            .OrderBy(tool => clearKind == "weeds" && tool.Kind == "scythe" ? 0 : 1)
            .ThenBy(tool => tool.SlotIndex)
            .FirstOrDefault();
    }

    private static bool TryReadOrdinaryClearanceTools(
        SnapshotEnvelope snapshot, out NativeOrdinaryClearanceTool[] tools)
    {
        tools = Array.Empty<NativeOrdinaryClearanceTool>();
        var inventory = ReadStateFieldValue(snapshot, "player", "inventory");
        if (!ReadableStatus(ReadStateFieldStatus(snapshot, "player", "inventory")) ||
            !inventory.HasValue || inventory.Value.ValueKind != JsonValueKind.Array)
            return false;

        var result = new List<NativeOrdinaryClearanceTool>();
        var slots = new HashSet<int>();
        foreach (var row in inventory.Value.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object) return false;
            var slot = NullableReadInt(row, "slot_index");
            if (!slot.HasValue || slot.Value < 0 || !slots.Add(slot.Value)) return false;
            if (row.TryGetProperty("is_empty", out var empty) && empty.ValueKind == JsonValueKind.True) continue;
            if (NullableReadInt(row, "stack") != 1) continue;
            var id = ReadString(row, "qualified_item_id");
            var kind = ReadString(row, "runtime_type") switch
            {
                "StardewValley.Tools.Pickaxe" when IsVanillaTieredToolId(id, "Pickaxe") => "pickaxe",
                "StardewValley.Tools.Axe" when IsVanillaTieredToolId(id, "Axe") => "axe",
                "StardewValley.Tools.Hoe" when IsVanillaTieredToolId(id, "Hoe") => "hoe",
                "StardewValley.Tools.MeleeWeapon" when id.StartsWith("(W)", StringComparison.Ordinal) =>
                    id is "(W)47" or "(W)53" or "(W)66" ? "scythe" : "melee_weapon",
                _ => string.Empty
            };
            // Locked vanilla 1.6.15: Tool.isHeavyHitter is true for exactly
            // MeleeWeapon/Hoe/Axe/Pickaxe; Object weeds require that predicate,
            // while ordinary breakable stone specifically requires Pickaxe.
            if (kind.Length > 0) result.Add(new(slot.Value, kind));
        }
        tools = result.ToArray();
        return true;
    }

    private static bool IsVanillaTieredToolId(string id, string toolName) =>
        id == "(T)" + toolName || id == "(T)Copper" + toolName ||
        id == "(T)Steel" + toolName || id == "(T)Gold" + toolName ||
        id == "(T)Iridium" + toolName;

    private sealed class NativeOrdinaryClearanceTool
    {
        public NativeOrdinaryClearanceTool(int slotIndex, string kind)
        {
            SlotIndex = slotIndex;
            Kind = kind;
        }
        public int SlotIndex { get; }
        public string Kind { get; }
    }
}
