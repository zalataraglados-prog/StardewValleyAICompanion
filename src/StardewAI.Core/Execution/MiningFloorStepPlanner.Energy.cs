using System;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.Execution;

namespace StardewAI.Core.Execution;

public sealed partial class MiningFloorStepPlanner
{
    private static MiningFloorStepPlan BudgetPickaxeStep(
        JsonElement mining, MiningFloorObjective objective, MiningFloorStepPlan step,
        Func<JsonElement, bool> canSpend)
    {
        var hasResources = TryFieldValue(mining, "player_resources", out var resources);
        var efficient = false;
        if (hasResources && resources.TryGetProperty("pickaxe_slots", out var tools) &&
            tools.ValueKind == JsonValueKind.Array)
        {
            if (tools.GetArrayLength() == 0) return Blocked("mine_stone_pickaxe_unavailable");
            // The native executor selects the first pickaxe, not necessarily the strongest one.
            var tool = tools[0];
            efficient = ReadBool(tool, "is_efficient");
            if (tools.GetArrayLength() > 1 && TryFieldValue(mining, "objects", out var objects) &&
                objects.ValueKind == JsonValueKind.Array)
            {
                var target = objects.EnumerateArray().FirstOrDefault(o =>
                    ReadInt(o, "tile_x") == step.TargetTileX && ReadInt(o, "tile_y") == step.TargetTileY);
                var damage = Math.Max(1, ReadInt(tool, "stone_damage_per_hit") ?? 1);
                if (ReadInt(target, "health_or_hits_remaining") is int hits && hits > 0)
                    step.EstimatedToolSwings = (int)Math.Ceiling((double)hits / damage);
            }
        }

        step.EnergyCost = PickaxeEnergyPolicy.WholeEnergy(
            ReadInt(resources, "mining_level") ?? 0, efficient, step.EstimatedToolSwings);
        if (ReadDouble(resources, "energy") is not double energy)
            return step;

        var reserve = Math.Max(1, objective.MinimumReserveEnergy ?? 0);
        var required = step.EnergyCost + reserve;
        if (energy >= required) return step;

        if (!TryFieldValue(mining, "tiles", out var tiles) || !TryCollision(tiles, out var grid, out var start))
            return Blocked("mine_stone_energy_recovery_context_unavailable");
        var search = Search(grid, start);
        if (TryFieldValue(mining, "monsters", out var monsters) &&
            SelectImmediateThreat(monsters, search, grid, start, objective.ThreatRadiusTiles,
                HasAvailableBomb(resources, canSpend), ReadMovementTileDuration(resources)) is null &&
            SelectFood(canSpend, resources, required, ReadInt(resources, "selected_slot_index"), forEnergy: true) is { } food)
            return food;
        return SelectMineExit(tiles, search, grid, "retreat_insufficient_pickaxe_energy") ??
            Blocked("insufficient_pickaxe_energy_and_exit_unreachable");
    }
}
