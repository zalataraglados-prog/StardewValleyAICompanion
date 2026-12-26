using System.Text.Json;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Execution;

public sealed partial class ActionQueueCompiler
{
    internal static string? PlacementExitBlockReason(string optionId, SmallModelActionParameter[] parameters,
        SnapshotEnvelope snapshot, bool atDispatch)
    {
        if (optionId is not ("executor.place_cookout_kit" or "executor.place_fence" or "executor.place_sign" or
            "executor.place_storage" or "executor.place_furniture"))
            return null;

        var action = new SmallModelAction { OptionId = optionId, Parameters = parameters };
        if (optionId == "executor.place_fence" && TryBoolParameter(action, "expected_is_gate", out var gate) && gate &&
            TryBoolParameter(action, "expected_gate_functional", out var functional) && functional)
            return null;

        // Check the placed footprint, not the inventory item's passability.
        // In particular the kit places a blocking big-craftable Torch.
        var furniture = optionId == "executor.place_furniture";
        if (furniture && (ReadParameter(action, "placement_endpoint") != "location_furniture" ||
            !TryBoolParameter(action, "expected_passable", out var passable) || passable))
            return null;

        var standX = ReadIntParameter(action, "stand_tile_x");
        var standY = ReadIntParameter(action, "stand_tile_y");
        if (atDispatch && ReadStateFieldIntOptional(snapshot, "player", "tile_x") is int x &&
            ReadStateFieldIntOptional(snapshot, "player", "tile_y") is int y)
        {
            standX = x;
            standY = y;
        }

        if (standX is not int sx || standY is not int sy ||
            ReadIntParameter(action, furniture ? "expected_anchor_x" : "target_tile_x") is not int ax ||
            ReadIntParameter(action, furniture ? "expected_anchor_y" : "target_tile_y") is not int ay ||
            ReadStateFieldValue(snapshot, "locations", "collision_grid") is not { ValueKind: JsonValueKind.Object } grid ||
            ReadInt(grid, "width") <= 0 || ReadInt(grid, "height") <= 0)
            return null;

        var width = furniture ? ReadIntParameter(action, "footprint_width") ?? 0 : 1;
        var height = furniture ? ReadIntParameter(action, "footprint_height") ?? 0 : 1;
        return PlacementExitPolicy.WouldSeal(sx, sy, ax, ay, width, height,
            (tx, ty) => PlacementCollisionGridBlocks(snapshot, tx, ty))
            ? optionId["executor.".Length..] + "_would_seal_stand" : null;
    }
}
