using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed class PetCareMainlineTests
{
    [Fact]
    public void TransparentBridgePublishesNoActiveObjectAsReadableEmptyIdentity()
    {
        var source = File.ReadAllText(FindRepositoryFile(
            "src", "StardewAI.TransparentBridge", "Adapters", "PlayerReadAdapter.cs"));

        Assert.Contains(
            "player is null ? null : player.ActiveObject?.QualifiedItemId ?? string.Empty",
            source,
            StringComparison.Ordinal);
        Assert.Contains("empty string means no active object", source, StringComparison.Ordinal);
    }

    private const string PetId = "11111111-2222-3333-4444-555555555555";

    [Fact]
    public void InitialPetAdoptionProjectionLocksTheExactNativeEventAndRainSettlementOrder()
    {
        var farmSource = File.ReadAllText(FindRepositoryFile(
            "src", "StardewAI.TransparentBridge", "Adapters", "FarmReadAdapter.cs"));
        var petSource = File.ReadAllText(FindRepositoryFile(
            "src", "StardewAI.TransparentBridge", "Adapters", "FarmReadAdapter.Pets.cs"));

        Assert.Contains("[\"initial_pet_adoption\"]", farmSource, StringComparison.Ordinal);
        Assert.Contains(
            "1590166/m 1000/t 600 930/d Mon Tue Thu Sat Sun/w sunny/h cat/H",
            petSource,
            StringComparison.Ordinal);
        Assert.Contains(
            "897405/m 1000/t 600 930/d Mon Tue Thu Sat Sun/w sunny/h dog/H",
            petSource,
            StringComparison.Ordinal);
        Assert.Contains(
            "62bc4fb3c7e3759c533967acad1459a5ca1769305665d08490d2be7f89d9482f",
            petSource,
            StringComparison.Ordinal);
        Assert.Contains(
            "30427c975b09bc5504262a21ad6d384a99c81cfb5a4437bf7a11daeff1798508",
            petSource,
            StringComparison.Ordinal);
        Assert.Contains("DayOfWeek.Wednesday or DayOfWeek.Friday", petSource, StringComparison.Ordinal);
        Assert.Contains("player.totalMoneyEarned >= 1000", petSource, StringComparison.Ordinal);
        Assert.Contains("player.eventsSeen.Contains(eventId)", petSource, StringComparison.Ordinal);
        Assert.Contains("var supportedPetType = petType is \"cat\" or \"dog\"", petSource, StringComparison.Ordinal);
        Assert.Contains("var eventAssetLocked = supportedPetType", petSource, StringComparison.Ordinal);
        Assert.Contains("LocalizedContentManager.LanguageCode.en", petSource, StringComparison.Ordinal);
        Assert.Contains(
            "base_english_event_script_matches_locked_base = baseEnglishScriptSha256 == expectedScriptSha256",
            petSource,
            StringComparison.Ordinal);
        Assert.Contains(
            "event_script_is_localized = scriptSha256 != baseEnglishScriptSha256",
            petSource,
            StringComparison.Ordinal);
        Assert.Contains(
            "current_rain_sets_outdoor_bowl_watered_after_location_and_character_day_updates_for_the_next_Pet.dayUpdate",
            petSource,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "new_day_outdoor_rain_sets_watered_before_location_day_updates",
            petSource,
            StringComparison.Ordinal);
    }

    [Fact]
    public void MaximumFriendshipPetStillFlowsForNativeGiftOpportunity()
    {
        var snapshot = Snapshot(PetStateJson());
        var availability = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, new[] { "farm.care_for_pets" }, includeExecutorCalibrationOptions: true);
        var candidate = Assert.Single(availability.Options.Single(option => option.OptionId == "farm.care_for_pets").EventCandidates);

        Assert.True(candidate.Available, string.Join(";", candidate.BlockReasons));
        Assert.Equal("pet_daily_interaction", candidate.Kind);
        Assert.Contains(candidate.Parameters, parameter => parameter.Name == "pet_gift_trigger_expected" && parameter.Value == "true");
        Assert.Contains(candidate.Parameters, parameter => parameter.Name == "expected_friendship_before" && parameter.Value == "1000");
        Assert.Contains(candidate.Parameters, parameter => parameter.Name == "expected_friendship_after" && parameter.Value == "1000");

        var ranked = new EventCandidateRanker().Rank(new BaselineTrainingReport(), availability);
        var plan = new DailyPlanCompiler().Compile(ranked, snapshot.StateHash);
        Assert.Equal(new[] { "select_safe_item_slot", "pet_interact" }, plan.Steps.Select(step => step.Kind));

        var queue = new ActionQueueCompiler().Compile(plan, snapshot);
        Assert.True(queue.Status == "pending", string.Join(";", queue.Items.SelectMany(item => item.BlockingReasons)));
        Assert.Equal(new[] { "executor.select_safe_item_slot", "executor.pet_interact" }, queue.Items.Select(item => item.OptionId));
        Assert.All(queue.Items, item => Assert.Empty(item.BlockingReasons));
    }

    [Fact]
    public void ReadyPetBowlFlowsWithTypedDelayedSettlementProjection()
    {
        var snapshot = Snapshot(PetBowlStateJson());
        var availability = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, new[] { "farm.care_for_pets" }, includeExecutorCalibrationOptions: true);
        var candidate = Assert.Single(availability.Options.Single(option => option.OptionId == "farm.care_for_pets").EventCandidates);

        Assert.True(candidate.Available, string.Join(";", candidate.BlockReasons));
        Assert.Equal("fill_pet_bowl", candidate.Kind);
        Assert.Contains(candidate.Parameters, parameter => parameter.Name == "expected_next_day_friendship_after" && parameter.Value == "1000");
        Assert.Contains(candidate.Parameters, parameter => parameter.Name == "expected_next_day_pet_love_mail" && parameter.Value == "true");

        var plan = new DailyPlanCompiler().Compile(
            new EventCandidateRanker().Rank(new BaselineTrainingReport(), availability), snapshot.StateHash);
        var step = Assert.Single(plan.Steps);
        Assert.Equal("fill_pet_bowl", step.Kind);
        Assert.Contains("keep_friendship_and_mail_as_delayed_settlement", step.SafetyConstraints);

        var queue = new ActionQueueCompiler().Compile(plan, snapshot);
        var item = Assert.Single(queue.Items);
        Assert.Equal("executor.fill_pet_bowl", item.OptionId);
        Assert.Empty(item.BlockingReasons);
    }

    [Fact]
    public void BowlRouteAvoidsEntirePetBoundsButReopensWhenThePassageClears()
    {
        var state = JsonNode.Parse(PetBowlStateJson())!;
        var tiles = state["locations"]!["collision_grid"]!["value"]!["notable_tiles"]!.AsArray();
        // The west stand (19,20) is only reachable via (19,21). The south stand is (20,21).
        foreach (var (x, y) in new[] { (20, 20), (21, 20), (20, 19), (19, 19), (18, 20) })
            tiles.Add(new JsonObject { ["tile_x"] = x, ["tile_y"] = y, ["collision_blocked"] = true });
        state["npcs"] = JsonNode.Parse("""
            {"social_interaction":{"status":"available","value":[{
              "current_instance_loaded":true,"location_id":"Farm","tile_x":20,"tile_y":21,
              "bounding_box_x":1246,"bounding_box_y":1344,"bounding_box_width":96,"bounding_box_height":32
            }]}}
            """);
        var npc = state["npcs"]!["social_interaction"]!["value"]![0]!;
        var evaluator = new CandidateOptionAvailabilityEvaluator();
        StardewAI.Contracts.Options.EventCandidate Bowl()
        {
            var availability = evaluator.Evaluate(Snapshot(state.ToJsonString()),
                ["farm.care_for_pets"], includeExecutorCalibrationOptions: true);
            return Assert.Single(availability.Options.Single().EventCandidates, c => c.Kind == "fill_pet_bowl");
        }

        var blocked = Bowl();
        Assert.False(blocked.Available);
        Assert.Contains("pet_bowl_no_reachable_adjacent_stand_tile", blocked.BlockReasons);
        npc["bounding_box_x"] = 1280;
        var detour = Bowl();
        Assert.True(detour.Available);
        Assert.Contains(detour.Parameters, p => p.Name == "stand_tile_x" && p.Value == "19");
        npc["current_instance_loaded"] = false;
        Assert.True(Bowl().Available);
        npc["current_instance_loaded"] = true;
        npc["location_id"] = "Town";
        npc["bounding_box_x"] = 1246;
        Assert.True(Bowl().Available);
        state["player"]!["tile_x"]!["value"] = 20;
        state["player"]!["tile_y"]!["value"] = 21;
        npc["location_id"] = "Farm";
        Assert.True(Bowl().Available);
    }

    [Fact]
    public void CustomPetRuntimeIsExcludedUpstream()
    {
        var snapshot = Snapshot(PetStateJson().Replace("StardewValley.Characters.Pet", "ExampleMod.CustomPet"));
        var availability = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, new[] { "farm.care_for_pets" }, includeExecutorCalibrationOptions: true);
        var candidate = Assert.Single(availability.Options.Single(option => option.OptionId == "farm.care_for_pets").EventCandidates);

        Assert.False(candidate.Available);
        Assert.Contains("unsupported_pet_runtime_type", candidate.BlockReasons);
    }

    [Theory]
    [InlineData(false, 2, true)]
    [InlineData(true, 2, false)]
    [InlineData(true, 3, true)]
    [InlineData(true, 40, true)]
    public void WateringPrefixUsesRealCareCandidatesAndOneWaterSupply(bool bowl, int water, bool fits)
    {
        var state = JsonNode.Parse(bowl ? PetBowlStateJson() : PetStateJson())!;
        if (bowl)
        {
            var row = state["farm"]!["pet_bowls"]!["value"]![0]!;
            row["watering_can_water_left"] = water;
            row["expected_watering_can_water_after"] = water - 1;
        }
        state["player"]!["watering_can_state"] = JsonSerializer.SerializeToNode(new
        {
            status = "available", value = new { projection_status = "exact_vanilla_power_zero",
                runtime_type = "StardewValley.Tools.WateringCan", slot_index = 4, capacity = 40,
                water_left = water, is_bottomless = false, energy_cost_per_power_zero_action = 2 }
        });
        var snapshot = Snapshot(state.ToJsonString());
        var availability = new CandidateOptionAvailabilityEvaluator().Evaluate(snapshot, ["farm.care_for_pets"], true);
        var care = Assert.Single(new EventCandidateRanker().Rank(new(), availability));
        care.Rank = 3;
        var first = DailyPlanJointCalendarTests.Work("water-a", 1, 2);
        var second = DailyPlanJointCalendarTests.Work("water-b", 2, 2);
        (first.TileX, first.TileY) = (10, 9);
        (second.TileX, second.TileY) = (9, 10);
        var request = new DailyPlanCompileRequest { StateHash = snapshot.StateHash, UseJointCalendar = true,
            RankedEventCandidates = [first, second, care], RequiredCandidateIds = [first.CandidateId, second.CandidateId] };
        var plan = new DailyPlanCompiler().CompileJointRequest(request, snapshot, 1000, 120, 100);
        Assert.Equal(2, plan.Steps.Count(s => s.Kind == "water_crop"));
        Assert.Equal(fits, plan.Steps.Any(s => s.Kind == (bowl ? "fill_pet_bowl" : "pet_interact")));
        if (!fits) Assert.Contains("watering_can_recheck_required", plan.CandidateAudit.Last().Reasons);
        if (fits)
        {
            care.Parameters = care.Parameters.Where(p => p.Name != "stand_tile_x").ToArray();
            var missing = new DailyPlanCompiler().CompileJointRequest(request, snapshot, 1000, 120, 100);
            Assert.Contains("route_origin_recheck_required", missing.CandidateAudit.Last().Reasons);
        }
    }

    internal static string PetStateJson()
    {
        return CommonState("""
        "pets":{"value":[{
          "pet_id":"PET_ID","runtime_type":"StardewValley.Characters.Pet","native_check_action_declaring_type":"StardewValley.Characters.Pet",
          "native_check_action_supported":true,"location_id":"Farm","tile_x":12,"tile_y":10,"name":"EvdPet","display_name":"EvdPet",
          "friendship_toward_farmer":1000,"friendship_after_daily_interaction":1000,"granted_friendship_for_pet":false,
          "granted_friendship_after_daily_interaction":true,"last_pet_day_for_player":null,"current_total_days":44,
          "times_pet_before":7,"times_pet_after_daily_interaction":8,"daily_interaction_friendship_delta":0,"safe_slot_index":3,
          "pet_love_mail_before":false,"pet_love_mail_after_daily_interaction":true,
          "marnie_pet_adoption_mail_before_or_pending":false,"marnie_pet_adoption_mail_after_daily_interaction":true,
          "gift_trigger_will_succeed":true,"gift_selection_status":"runtime_observed_global_rng_selection","action_status":"ready"
        }],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
        "pet_bowls":{"value":[],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
        """).Replace("PET_ID", PetId);
    }

    internal static string PetBowlStateJson()
    {
        return CommonState("""
        "pets":{"value":[],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
        "pet_bowls":{"value":[{
          "location_id":"Farm","runtime_type":"StardewValley.Buildings.PetBowl","building_tile_x":18,"building_tile_y":18,
          "action_tile_x":20,"action_tile_y":20,"watered":false,"assigned_pet_id":"PET_ID","assigned_pet_present":true,
          "friendship_before_next_day":994,"friendship_after_fill_and_next_day_update":1000,"delayed_friendship_delta":6,
          "pet_love_mail_before":false,"pet_love_mail_after_fill_and_next_day_update":true,
          "marnie_pet_adoption_mail_before_or_pending":false,"marnie_pet_adoption_mail_after_fill_and_next_day_update":true,
          "delayed_settlement":"Pet.dayUpdate consumes watered=true and applies min(1000,friendship+6)",
          "watering_can_slot_index":4,"watering_can_water_left":40,"watering_can_bottomless":false,
          "watering_can_runtime_type":"StardewValley.Tools.WateringCan",
          "expected_watering_can_water_after":39,"watering_energy_cost":2,"action_status":"ready"
        }],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
        """).Replace("PET_ID", PetId);
    }

    private static string CommonState(string farmField)
    {
        return """
        {
          "player":{
            "location_id":{"value":"Farm","status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "tile_x":{"value":10,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "tile_y":{"value":10,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
            ,"energy":{"value":270,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
            ,"inventory":{"value":[],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
            ,"current_tool_index":{"value":0,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
            ,"active_object_qualified_id":{"value":null,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
            ,"safe_item_context":{"value":{"safe_slot_available":true,"safe_slot_index":3},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "farm":{FARM_FIELD},
          "quests":{"mail_received":{"value":[],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}},
          "menus":{"active_menu":{"value":{"is_open":false,"type":"none"},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}},
          "current_location":{"map":{"value":{"location_id":"Farm","width":100,"height":100},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}},
          "locations":{
            "collision_grid":{"value":{"location_id":"Farm","width":100,"height":100,"notable_tiles":[]},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "route_action_branch_coverage":{"value":{"rows":[]},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          }
        }
        """.Replace("FARM_FIELD", farmField);
    }

    internal static SnapshotEnvelope Snapshot(string json)
    {
        var state = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json, JsonOptions)!;
        return new SnapshotEnvelope
        {
            StateHash = SnapshotHash.ComputeStateHash(state),
            GameTick = 1,
            RealTimestamp = "2026-08-07T00:00:00Z",
            Completeness = "complete",
            State = state
        };
    }

    private static string FindRepositoryFile(params string[] parts)
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        return Path.Combine(new[] { root }.Concat(parts).ToArray());
    }

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
}
