using System.Text.Json.Nodes;
using StardewAI.Contracts.Training;

namespace StardewAI.LiveTrainingLoop;

public static partial class QueueReplanFilter
{
    private const string RejectedGrab = StardewAI.Core.Training.DailyObjectiveFilter.RejectedGrab;

    // The preflight used normal quality. A full bag can still reject the
    // actual item. Do not roll quality here or assign the crop any credit.
    public static bool DeferRejectedGrab(List<JsonObject> suppressed, SelectedQueueCandidateLock candidate,
        TrainingExecutionRequest request, JsonObject execution, JsonObject before, JsonObject after)
    {
        var row = candidate.RankedCandidate;
        if (candidate.OptionId != "farm.maintain_crops" || candidate.ObjectiveContinuation is not null ||
            ReadString(row, "kind") != "harvest_crop_tile" || ReadString(row, "option_id") != candidate.OptionId ||
            ReadString(row, "candidate_id") != candidate.CandidateId || string.IsNullOrWhiteSpace(candidate.CandidateId) ||
            request.OptionId != "executor.harvest_crop" || request.HarvestMethod != "Grab" ||
            request.TargetTileX is not int x || request.TargetTileY is not int y ||
            (int?)row["tile_x"] != x || (int?)row["tile_y"] != y ||
            ReadString(execution, "option_id") != request.OptionId || ReadString(execution, "status") != "blocked" ||
            ReadString(execution, "primitive_verification_status") != "observed_mismatch" ||
            execution["block_reasons"] is not JsonArray { Count: 1 } reasons ||
            reasons[0]?.ToString() != "harvest_crop_inventory_did_not_change" ||
            (bool?)execution["after_snapshot_fresh"] != true || (bool?)execution["feedback_available"] != true ||
            string.IsNullOrWhiteSpace(request.QueueItemId) || ReadString(execution, "queue_item_id") != request.QueueItemId ||
            string.IsNullOrWhiteSpace(request.BeforeStateHash) || ReadString(after, "state_hash").Length == 0 ||
            ReadString(execution, "before_state_hash") != request.BeforeStateHash ||
            ReadString(before, "state_hash") != request.BeforeStateHash ||
            ReadString(after, "state_hash") != ReadString(execution, "after_state_hash")) return false;

        var stop = new JsonObject
        {
            ["kind"] = RejectedGrab, ["option_id"] = candidate.OptionId, ["candidate_id"] = candidate.CandidateId,
            ["location_id"] = ReadString(row, "location_id"), ["tile_x"] = x, ["tile_y"] = y,
            ["item"] = ReadString(row, "qualified_item_id"), ["seed"] = ReadCandidateParameter(row, "harvest_source_seed_id"),
            ["day"] = SnapshotDayKey(before)
        };
        if (FullGrabContext(before, stop) is not { } context || !JsonNode.DeepEquals(context, FullGrabContext(after, stop)))
            return false;
        stop["context"] = context;
        return AddSuppressedContinuation(suppressed, stop);
    }

    public static void RecheckRejectedGrabs(List<JsonObject> suppressed, JsonObject current) =>
        suppressed.RemoveAll(stop => ReadString(stop, "kind") == RejectedGrab &&
            !JsonNode.DeepEquals(stop["context"], FullGrabContext(current, stop)));

    private static JsonObject? FullGrabContext(JsonObject frame, JsonObject stop)
    {
        var state = frame["state"];
        var player = state?["player"];
        var item = ReadString(stop, "item");
        var location = ReadString(stop, "location_id");
        if (item.Length == 0 || location.Length == 0 || ReadString(stop, "seed").Length == 0 ||
            ReadString(stop, "day").Length == 0 || SnapshotDayKey(frame) != ReadString(stop, "day") ||
            (string?)player?["location_id"]?["value"] != location ||
            (string?)player["inventory_capacity"]?["status"] != "available" ||
            (int?)player["inventory_capacity"]?["value"]?["empty_slots"] != 0 ||
            (bool?)player["inventory_capacity"]?["value"]?["has_empty_slot"] != false ||
            (string?)player["inventory"]?["status"] != "available" ||
            player["inventory"]?["value"] is not JsonArray bag ||
            (string?)state?["current_location"]?["crops"]?["status"] != "available" ||
            state["current_location"]?["crops"]?["value"] is not JsonArray crops) return null;

        bool OnTile(JsonObject row) => (int?)row["tile_x"] == (int?)stop["tile_x"] &&
            (int?)row["tile_y"] == (int?)stop["tile_y"];
        var tiles = crops.OfType<JsonObject>().Where(OnTile).Take(2).ToArray();
        if (tiles is not [var crop] || ReadString(crop, "location_id") != location ||
            ReadString(crop, "harvest_item_qualified_id") != item ||
            ReadString(crop, "harvest_source_seed_id") != ReadString(stop, "seed") ||
            ReadString(crop, "harvest_method") != "Grab" || (bool?)crop["forage_crop"] != false ||
            (bool?)crop["dead"] != false || (bool?)crop["ready_for_harvest"] != true) return null;

        var stacks = bag.OfType<JsonObject>().Where(i => ReadString(i, "qualified_item_id") == item).ToArray();
        if (!stacks.Any(i => (int?)i["quality"] == 0 && (int?)i["stack"] is > 0 &&
            (int?)i["stack"] < (int?)i["maximum_stack_size"])) return null;
        // Only inputs relevant to this harvest survive a rerank. A tool swing,
        // a clock change or a different crop should not restart the same attempt.
        var skill = (player["skills_detail"]?["value"]?["skills"] as JsonArray)?.OfType<JsonObject>()
            .FirstOrDefault(row => ReadString(row, "skill_id") == "farming");
        var dirt = (state["current_location"]?["planting_context"]?["value"]?["hoe_dirt_tiles"] as JsonArray)?
            .OfType<JsonObject>().FirstOrDefault(OnTile);
        return new JsonObject
        {
            ["stacks"] = new JsonArray(stacks.Select(i => new JsonArray(i["slot_index"]?.DeepClone(),
                i["quality"]?.DeepClone(), i["stack"]?.DeepClone(), i["maximum_stack_size"]?.DeepClone(),
                i["stack_group"]?.DeepClone())).ToArray()),
            ["level"] = skill?["effective_level"]?.DeepClone(),
            ["fertilizer"] = dirt?["fertilizer_id"]?.DeepClone()
        };
    }
}
