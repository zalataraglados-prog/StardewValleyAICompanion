using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;

namespace StardewAI.Core.Tests;

public sealed partial class BookReadingMainlineTests
{
    internal static SnapshotEnvelope Books(int first, int count, bool extra)
    {
        var root = JsonNode.Parse(StateJson(250))!;
        var player = root["player"]!;
        var books = player["book_candidates"]!["value"]!.AsArray();
        var template = books[0]!.DeepClone();
        books.Clear();
        var items = new JsonArray();
        void Book(int slot, int stack)
        {
            var row = template.DeepClone();
            row["slot_index"] = slot;
            row["stack_before"] = stack;
            row["stack_after"] = stack - 1;
            books.Add(row);
            items.Add(new JsonObject { ["slot_index"] = slot, ["qualified_item_id"] = "(O)SkillBook_3",
                ["item_id"] = "SkillBook_3", ["stack"] = stack, ["category"] = -103, ["quality"] = 0,
                ["runtime_type"] = "StardewValley.Object", ["is_empty"] = false });
        }
        Book(first, count);
        if (extra) Book(2, 1);
        items.Add(new JsonObject { ["slot_index"] = 3, ["qualified_item_id"] = "(O)390", ["stack"] = 1,
            ["quality"] = 0, ["runtime_type"] = "StardewValley.Object", ["is_empty"] = false });
        player["inventory"]!["value"] = items;
        root["farm"] = JsonSerializer.SerializeToNode(new { material_inventory_graph = new { status = "available",
            value = new { schema_version = "material_inventory_graph.v1", status = "available", player_id = 123,
                inventory_nodes = new[] { new { node_id = "player:123", inventory_kind = "player_inventory",
                    supply_state = "available", actor_use_authorized = true, slots = items } } } } });
        var s = Snapshot(root.ToJsonString());
        s.SaveId = new() { Status = "available", Value = "books" };
        s.PlayerId = new() { Status = "available", Value = "123" };
        return s;
    }

    private static string StateJson(int miningDelta)
    {
        var deltas = JsonSerializer.Serialize(new[]
        {
            new { SkillId = "mining", SkillIndex = 3, Delta = miningDelta }
        });
        var escapedDeltas = JsonSerializer.Serialize(deltas);
        var levelDeltas = JsonSerializer.Serialize(new[]
        {
            new { SkillId = "mining", SkillIndex = 3, LevelBefore = 0, LevelAfter = 1, NewLevelsQueued = new[] { 1 } }
        });
        var escapedLevelDeltas = JsonSerializer.Serialize(levelDeltas);
        var newLevelsBefore = JsonSerializer.Serialize(Array.Empty<object>());
        var escapedNewLevelsBefore = JsonSerializer.Serialize(newLevelsBefore);
        var newLevelsAfter = JsonSerializer.Serialize(new[] { new { SkillIndex = 3, Level = 1 } });
        var escapedNewLevelsAfter = JsonSerializer.Serialize(newLevelsAfter);
        var tags = JsonSerializer.Serialize(new[] { "book_item" });
        var escapedTags = JsonSerializer.Serialize(tags);
        var recipes = JsonSerializer.Serialize(Array.Empty<string>());
        var escapedRecipes = JsonSerializer.Serialize(recipes);
        return $$$"""
        {
          "player": {
            "location_id":{"value":"Farm","status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "inventory":{"value":[{"slot_index":0,"item_id":"SkillBook_3","qualified_item_id":"(O)SkillBook_3","stack":1,"category":-103}],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "skills_detail":{"value":{"scoring_level":0,"skills":[]},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "book_candidates":{"value":[{
              "slot_index":0,"item_id":"SkillBook_3","qualified_item_id":"(O)SkillBook_3","display_name":"Mining Monthly","runtime_type":"StardewValley.Object","category":-103,
              "stack_before":1,"stack_after":0,"temporarily_invisible":false,
              "context_tags_native_order":{{{tags}}},"context_tags_native_order_json":{{{escapedTags}}},"matched_book_experience_tag":"",
              "already_read_stat_key":"SkillBook_3","already_read_stat_before":0,
              "native_branch":"skill_book","native_branch_status":"exact","experience_calls":[{"SkillId":"mining","SkillIndex":3,"Amount":250}],
              "experience_deltas":{{{deltas}}},"experience_deltas_json":{{{escapedDeltas}}},"mastery_experience_delta":0,"experience_projection_status":"exact_native_gain_experience_order",
              "skill_level_deltas":{{{levelDeltas}}},"skill_level_deltas_json":{{{escapedLevelDeltas}}},
              "new_levels_before":{{{newLevelsBefore}}},"new_levels_before_json":{{{escapedNewLevelsBefore}}},
              "new_levels_after":{{{newLevelsAfter}}},"new_levels_after_json":{{{escapedNewLevelsAfter}}},
              "native_feedback_callbacks":"native_book_animation_1000ms;music_duck_4000ms;book_read_sound;skill_book_message_suppressed_for_new_level_menu",
              "book_stat_key":"","book_stat_before":null,"book_stat_after":null,
              "read_a_book_mail_before":false,"read_a_book_mail_after":false,
              "well_read_achievement_before":false,"well_read_achievement_after":false,"well_read_achievement_will_unlock":false,
              "well_read_achievement_definition_loaded":true,"well_read_achievement_game_mode_allows_unlock":true,
              "well_read_hatter_mail_before":false,"well_read_hatter_mail_after":false,
              "well_read_dialogue_event_seen_before":false,"well_read_dialogue_event_seen_after":false,"well_read_ui_sound_platform_callbacks":"not_triggered",
              "cooking_recipes_added":{{{recipes}}},"cooking_recipes_added_json":{{{escapedRecipes}}},"cooking_recipes_added_count":0,
              "player_can_move":true,"event_up":false,"festival_active":false,"fade_to_black":false,"swimming":false,"bathing_clothes":false,"on_bridge":false,"active_menu_clear":true,
              "available":true,"block_reasons":[]
            }],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "menus":{"active_menu":{"value":{"is_open":false,"type":"none"},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}},
          "time":{"time":{"value":600,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}}
        }
        """;
    }

    private static SnapshotEnvelope Snapshot(string json)
    {
        var state = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json, JsonOptions)!;
        return new SnapshotEnvelope
        {
            StateHash = SnapshotHash.ComputeStateHash(state),
            GameTick = 1,
            RealTimestamp = "2026-07-18T00:00:00Z",
            Completeness = "complete",
            State = state
        };
    }

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
}
