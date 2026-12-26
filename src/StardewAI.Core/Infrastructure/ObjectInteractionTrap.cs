using System;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Infrastructure;

internal static class ObjectInteractionTrap
{
    internal const string Reason = "destructive_object_trap_preamble_blocked";

    internal static bool Applies(string optionId) => optionId is
        "executor.collect_machine_output" or "executor.forge_item" or "executor.tailor_item" or
        "mining.choose_dwarf_statue_power" or "rewards.claim_pot_of_gold" or "rewards.claim_statue_blessing" or
        "executor.collect_spawned_object" or "executor.interact";

    internal static bool Blocks(SnapshotEnvelope snapshot, EventCandidate candidate) =>
        candidate.Kind is "collect_machine_output_tile" or "forge_item" or "tailor_item" or
            "choose_dwarf_statue_power" or "claim_pot_of_gold" or "claim_statue_blessing" or "collect_spawned_object" &&
        Blocks(snapshot, candidate.Parameters, candidate.LocationId, candidate.TileX, candidate.TileY,
            candidate.Kind == "collect_machine_output_tile");

    internal static bool Blocks(SnapshotEnvelope snapshot, string optionId, SmallModelActionParameter[] parameters) =>
        Applies(optionId) && Blocks(snapshot, parameters, null, null, null, optionId == "executor.collect_machine_output");

    private static bool Blocks(SnapshotEnvelope snapshot, SmallModelActionParameter[] parameters,
        string? location, int? x, int? y, bool machine)
    {
        if (ReadStateFieldValue(snapshot, "player", "object_trap_recovery") is not { ValueKind: JsonValueKind.Object } trap ||
            !ReadBool(trap, "trapped_by_four_non_passable_objects") ||
            !trap.TryGetProperty("adjacent_objects", out var neighbors) || neighbors.ValueKind != JsonValueKind.Array)
            return false;

        string? Param(string name) => parameters.FirstOrDefault(p => p.Name == name)?.Value;
        int? Coord(string name) => int.TryParse(Param(name), out var value) ? value : null;

        // This projection describes the current stand only. A later approach must
        // be checked again at the new stand, not against the original neighbors.
        location ??= Param("target_location") ?? Param("machine_location_id") ?? Param("location_id");
        x ??= Coord("target_tile_x") ?? Coord("interaction_tile_x");
        y ??= Coord("target_tile_y") ?? Coord("interaction_tile_y");
        var here = ReadStateFieldString(snapshot, "player", "location_id");
        var px = ReadStateFieldIntOptional(snapshot, "player", "tile_x");
        var py = ReadStateFieldIntOptional(snapshot, "player", "tile_y");
        if (ReadString(trap, "location_id") != here || !string.IsNullOrEmpty(location) && location != here ||
            px != NullableReadInt(trap, "player_tile_x") || py != NullableReadInt(trap, "player_tile_y") ||
            Coord("stand_tile_x") is int sx && sx != px || Coord("stand_tile_y") is int sy && sy != py)
            return false;

        var direct = machine || Param("forge_source_kind") is not (null or "forge_action") ||
            Param("tailoring_source_kind") is not (null or "tailoring_action");
        foreach (var row in neighbors.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object || !ReadBool(row, "object_present") ||
                NullableReadInt(row, "tile_x") != x || NullableReadInt(row, "tile_y") != y)
                continue;

            // Direct calls don't require an empty hand. Map actions enter this
            // branch only for an interactive object, not an ordinary forage pickup.
            return ReadBool(row, "native_null_tool_branch_reachable") &&
                (direct || ReadBool(trap, "player_not_riding_horse", true) &&
                    ReadString(row, "object_type") is "Crafting" or "interactive");
        }

        return false;
    }
}
