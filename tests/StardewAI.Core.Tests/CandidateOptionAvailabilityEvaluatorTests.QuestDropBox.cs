using StardewAI.Core.OptionRegistry;

namespace StardewAI.Core.Tests;

public sealed partial class CandidateOptionAvailabilityEvaluatorTests
{
    [Theory]
    [InlineData(true, true, false, null)]
    [InlineData(false, true, false, "matching_drop_box_action_tile_not_found:crop_box")]
    [InlineData(true, false, false, "current_location_drop_box_collision_grid_unavailable")]
    [InlineData(true, true, true, "matching_drop_box_action_tile_has_no_stand_tile:crop_box")]
    public void DonateObjectiveDistinguishesMissingBoxFromUnconfirmedStand(
        bool matchingBox, bool hasGrid, bool allStandsBlocked, string? expectedBlock)
    {
        var notableTiles = allStandsBlocked ? """
            [
              {"tile_x":9,"tile_y":10,"collision_blocked":true},
              {"tile_x":11,"tile_y":10,"collision_blocked":true},
              {"tile_x":10,"tile_y":9,"collision_blocked":true},
              {"tile_x":10,"tile_y":11,"collision_blocked":true}
            ]
            """ : "[]";
        var grid = hasGrid ? $$"""
          "locations": {
            "collision_grid": {"value":{"width":20,"height":20,"notable_tiles":{{notableTiles}}},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
        """ : string.Empty;
        var snapshot = Snapshot("""
        {
          "player": {
            "location_id": {"value":"Farm","status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "tile_x": {"value":8,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "tile_y": {"value":10,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "inventory": {"value":[{"slot_index":2,"item_id":"24","qualified_item_id":"(O)24","stack":5,"is_empty":false,"context_tags":["item_parsnip","category_vegetable"]}],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          GRID_STATE
          "current_location": {
            "drop_box_action_tiles": {"value":[{"tile_x":10,"tile_y":10,"action":"DropBox MAP_BOX_ID","action_type":"DropBox","box_id":"MAP_BOX_ID"}],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "quests": {
            "active_quests": {"value":[],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "special_orders": {"value":[{
              "quest_key":"CropOrder","quest_name":"Crop Order","quest_state":"InProgress","special_rule":"","is_island_order":0,
              "objectives":[{
                "description":"Donate crops","current_count":0,"max_count":10,"runtime_type":"DonateObjective","fail_on_completion":false,"complete":false,
                "per_type_fields":{
                  "available":true,"acceptable_context_tag_sets":["category_vegetable"],"drop_box":"crop_box",
                  "drop_box_game_location":"Farm","resolved_drop_box_game_location":"Farm","drop_box_tile_x":10,"drop_box_tile_y":10,
                  "minimum_capacity":9,"confirmed":false
                }
              }],
              "rewards":[{"runtime_type":"MoneyReward","available":true,"amount":500}]
            }],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "completed_special_orders": {"value":[],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "accepted_special_order_types": {"value":[],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "mail_received": {"value":[],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "menus": {
            "active_menu": {"value":{"is_open":false},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "time": {
            "time": {"value":900,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "world_progress": {
            "community_center": {"value":{},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "achievements": {"value":[],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          }
        }
        """.Replace("GRID_STATE", grid)
            .Replace("MAP_BOX_ID", matchingBox ? "crop_box" : "other_box"));

        var option = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, new[] { "quest.advance" }, includeExecutorCalibrationOptions: true)
            .Options[0];

        var candidate = Assert.Single(option.EventCandidates);
        if (expectedBlock is not null)
        {
            Assert.False(candidate.Available);
            Assert.Contains(expectedBlock, candidate.BlockReasons);
            return;
        }

        Assert.Equal("quest_drop_box_donation", candidate.Kind);
        Assert.True(candidate.Available);
        Assert.Equal(2, candidate.SlotIndex);
        Assert.Equal(5, candidate.Quantity);
        Assert.Contains(candidate.Parameters, parameter =>
            parameter.Name == "quest_drop_box_id" && parameter.Value == "crop_box");
        Assert.Contains(candidate.Parameters, parameter =>
            parameter.Name == "target_tile_x" && parameter.Value == "10");
    }
}
