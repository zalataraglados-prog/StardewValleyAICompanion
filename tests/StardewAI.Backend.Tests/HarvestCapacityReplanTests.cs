using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Training;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed class HarvestCapacityReplanTests
{
    private static JsonObject Frame() => JsonSerializer.SerializeToNode(new
    {
        state_hash = "before", state = new
        {
            time = new { year = new { value = 1 }, season = new { value = "summer" }, day = new { value = 6 } },
            player = new
            {
                location_id = new { value = "Farm" },
                inventory_capacity = new { status = "available", value = new { empty_slots = 0, has_empty_slot = false } },
                inventory = new { status = "available", value = new[] {
                    new { slot_index = 0, qualified_item_id = "(O)24", stack = 3, quality = 0, maximum_stack_size = 999 }
                } },
                skills_detail = new { value = new { skills = new[] { new { skill_id = "farming", effective_level = 1 } } } }
            },
            current_location = new
            {
                crops = new { status = "available", value = new[] { new
                {
                    tile_x = 8, tile_y = 9, location_id = "Farm", dead = false, ready_for_harvest = true,
                    harvest_method = "Grab", harvest_item_qualified_id = "(O)24", harvest_source_seed_id = "472", forage_crop = false
                } } },
                planting_context = new { value = new { hoe_dirt_tiles = new[] { new { tile_x = 8, tile_y = 9, fertilizer_id = "" } } } }
            }
        }
    })!.AsObject();

    [Theory]
    [InlineData("same")]
    [InlineData("empty")]
    [InlineData("stack")]
    [InlineData("quality")]
    [InlineData("other_seed")]
    [InlineData("new_day")]
    [InlineData("skill")]
    [InlineData("fertilizer")]
    [InlineData("other_map")]
    [InlineData("different_failure")]
    [InlineData("scythe")]
    [InlineData("stale")]
    [InlineData("wrong_item")]
    [InlineData("prior_success")]
    [InlineData("no_capacity")]
    [InlineData("moved")]
    [InlineData("not_ready")]
    [InlineData("unbound")]
    public void OnlyFreshRefusalOfSameFullBagGrabDefersOneCrop(string mode)
    {
        const string id = "harvest:Farm:8,9";
        var row = JsonSerializer.SerializeToNode(new
        {
            option_id = "farm.maintain_crops", kind = "harvest_crop_tile", location_id = "Farm",
            qualified_item_id = "(O)24", candidate_id = id, tile_x = 8, tile_y = 9,
            parameters = new[] { new { name = "harvest_source_seed_id", value = "472" } }
        })!.AsObject();
        var selected = new SelectedQueueCandidateLock(0, id, "farm.maintain_crops", row, null);
        var request = new TrainingExecutionRequest
        {
            QueueItemId = "one", OptionId = "executor.harvest_crop", BeforeStateHash = "before",
            TargetTileX = 8, TargetTileY = 9, HarvestMethod = "Grab"
        };
        var result = new JsonObject
        {
            ["queue_item_id"] = "one", ["option_id"] = request.OptionId, ["status"] = "blocked",
            ["before_state_hash"] = "before", ["after_state_hash"] = "after", ["primitive_verification_status"] = "observed_mismatch",
            ["after_snapshot_fresh"] = true, ["feedback_available"] = true,
            ["block_reasons"] = new JsonArray("harvest_crop_inventory_did_not_change")
        };
        var before = Frame();
        var after = Frame();
        after["state_hash"] = "after";
        var state = after["state"]!;
        var bag = state["player"]!["inventory"]!["value"]!;
        var crop = state["current_location"]!["crops"]!["value"]![0]!;
        var stops = new List<JsonObject>();
        switch (mode)
        {
            case "different_failure": result["block_reasons"] = new JsonArray("harvest_crop_not_ready"); break;
            case "scythe": request.HarvestMethod = "Scythe"; break;
            case "stale": result["after_snapshot_fresh"] = false; break;
            case "wrong_item": result["queue_item_id"] = "two"; break;
            case "prior_success": result["status"] = "applied"; break;
            case "no_capacity": state["player"]!["inventory_capacity"]!["status"] = "unknown"; break;
            case "moved": request.TargetTileX = 10; break;
            case "not_ready": crop["ready_for_harvest"] = false; break;
            case "unbound": selected = selected with { OptionId = "quest.advance" }; break;
        }
        var shouldDefer = mode is "same" or "empty" or "stack" or "quality" or "other_seed" or
            "new_day" or "skill" or "fertilizer" or "other_map";
        Assert.Equal(shouldDefer, QueueReplanFilter.DeferRejectedGrab(stops, selected, request, result, before, after));
        if (!shouldDefer) return;

        var neighbor = row.DeepClone();
        neighbor["candidate_id"] = "harvest:Farm:9,9";
        neighbor["tile_x"] = 9;
        var candidates = new JsonArray(row, neighbor);
        var retained = Assert.Single(QueueReplanFilter.FilterSuppressedContinuations(candidates, stops));
        Assert.Equal("harvest:Farm:9,9", (string?)retained!["candidate_id"]);
        switch (mode)
        {
            case "empty": state["player"]!["inventory_capacity"]!["value"]!["empty_slots"] = 1; break;
            case "stack": bag[0]!["stack"] = 4; break;
            case "quality": bag[0]!["quality"] = 1; break;
            case "other_seed": crop["harvest_source_seed_id"] = "new"; break;
            case "new_day": state["time"]!["day"]!["value"] = 7; break;
            case "skill": state["player"]!["skills_detail"]!["value"]!["skills"]![0]!["effective_level"] = 2; break;
            case "fertilizer": state["current_location"]!["planting_context"]!["value"]!["hoe_dirt_tiles"]![0]!["fertilizer_id"] = "368"; break;
            case "other_map": state["player"]!["location_id"]!["value"] = "Town"; break;
            case "same": state["time"]!["time"] = new JsonObject { ["value"] = 1200 }; break;
        }
        QueueReplanFilter.RecheckRejectedGrabs(stops, after);
        Assert.Equal(mode == "same" ? 1 : 2, QueueReplanFilter.FilterSuppressedContinuations(candidates, stops).Count);
    }
}
