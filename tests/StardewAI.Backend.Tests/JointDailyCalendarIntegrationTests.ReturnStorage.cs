using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed partial class JointDailyCalendarIntegrationTests
{
    [Theory]
    [InlineData("ready")]
    [InlineData("terrain")]
    [InlineData("terrain_bad_speed")]
    [InlineData("terrain_other_change")]
    [InlineData("terrain_wrong_evidence")]
    [InlineData("terrain_missing")]
    [InlineData("terrain_later_tick")]
    [InlineData("terrain_invalid_record")]
    [InlineData("terrain_stale_hash")]
    [InlineData("same_bag")]
    [InlineData("other_owner")]
    [InlineData("other_chest")]
    [InlineData("inaccessible")]
    [InlineData("full")]
    [InlineData("other_map")]
    [InlineData("stale")]
    [InlineData("walk_only")]
    [InlineData("different_day")]
    [InlineData("late")]
    public void RestartDailyPlanOnlyAfterTheNewChestAndFreeSlotAreVerified(string scenario)
    {
        PrepareLastLeg(scenario);
    }

    [Theory]
    [InlineData("returned", true)]
    [InlineData("via_bus", true)]
    [InlineData("via_town_and_bus", true)]
    [InlineData("via_wrong_goal", false)]
    [InlineData("via_failed", false)]
    [InlineData("via_different_map", false)]
    [InlineData("via_wrong_player", false)]
    [InlineData("via_blocked_final", false)]
    [InlineData("via_interrupted", false)]
    [InlineData("unmarked", false)]
    [InlineData("early_placement_rejected", false)]
    [InlineData("another_goal", false)]
    [InlineData("blocked", false)]
    [InlineData("wrong_route", false)]
    [InlineData("not_a_crossing", false)]
    [InlineData("unverified_step", false)]
    [InlineData("different_owner", false)]
    [InlineData("wrong_chest", false)]
    [InlineData("chest_full", false)]
    [InlineData("bag_has_space", false)]
    [InlineData("open_menu", false)]
    [InlineData("new_day", false)]
    [InlineData("wrong_hash", false)]
    public void FullBagOnlyReopensPlanningOnceAfterReturningToTheVerifiedChest(string scenario, bool expected)
    {
        var (ingress, landed) = PrepareLastLeg(scenario == "early_placement_rejected" ? "same_bag" : "ready");
        var before = Arrival(1640, false);
        static JsonNode Field(object value) => JsonSerializer.SerializeToNode(new { status = "available", value })!;
        var player = before.State["player"].Deserialize<JsonObject>()!;
        player["location_id"] = Field("BusStop");
        before.State["player"] = JsonSerializer.SerializeToElement(player);
        before.StateHash = SnapshotHash.ComputeStateHash(before.State);
        var origin = JsonSerializer.SerializeToNode(before, Json)!.AsObject();
        var rank = new JsonObject { ["global_primary_budget_recovery"] = new JsonObject {
            ["reason"] = scenario == "another_goal" ? "late" : NativeSaveIngressRecovery.NoWorkReason } };
        var receipt = JsonSerializer.SerializeToNode(new
        {
            source_state_hash = before.StateHash, after_state_hash = "after", selected_candidate_id = "recovery:native_save_boundary",
            selected_candidate_completed = true, queue_progress_verified = true, after_snapshot_fresh = true,
            status = scenario == "blocked" ? "blocked" : "applied", primitive_verification_status = "verified",
            option_id = "executor.traverse_connector",
            changed_facts = new[] { new { path = "player.location_id", before = "BusStop", after = scenario == "wrong_route" ? "Town" : "Farm" } },
            step_results = new[] { new { option_id = scenario == "not_a_crossing" ? "executor.move_to_tile" : "executor.traverse_connector",
                status = "applied", primitive_verification_status = scenario == "unverified_step" ? "missing" : "verified",
                after_snapshot_fresh = true, before_state_hash = before.StateHash, after_state_hash = "after" } }
        })!.AsObject();

        var current = Arrival(1650, false);
        player = current.State["player"].Deserialize<JsonObject>()!;
        player["inventory_capacity"] = Field(new { empty_slots = scenario == "bag_has_space" ? 1 : 0,
            has_empty_slot = scenario == "bag_has_space" });
        current.State["player"] = JsonSerializer.SerializeToElement(player);
        current.State["menus"] = JsonSerializer.SerializeToElement(new { active_menu = Field(new { is_open = scenario == "open_menu" }) });
        var farm = landed.State["farm"].Deserialize<JsonObject>()!;
        var node = farm["material_inventory_graph"]!["value"]!["inventory_nodes"]![0]!;
        if (scenario == "wrong_chest") node["tile_x"] = 61;
        if (scenario == "chest_full") node["capacity"] = 0;
        current.State["farm"] = JsonSerializer.SerializeToElement(farm);
        current.StateHash = SnapshotHash.ComputeStateHash(current.State);
        var frame = JsonSerializer.SerializeToNode(current, Json)!.AsObject();
        if (scenario == "different_owner") frame["player_id"]!["value"] = "456";
        if (scenario == "wrong_hash") frame["state_hash"] = "stale";
        var day = QueueReplanFilter.SnapshotDayKey(origin);
        void Hop(string from, string to, bool first)
        {
            var prior = Arrival(1620, false);
            var farmer = prior.State["player"].Deserialize<JsonObject>()!;
            farmer["location_id"] = Field(from);
            prior.State["player"] = JsonSerializer.SerializeToElement(farmer);
            prior.StateHash = SnapshotHash.ComputeStateHash(prior.State);
            var state = JsonSerializer.SerializeToNode(prior, Json)!.AsObject();
            if (scenario == "via_wrong_player") state["player_id"]!["value"] = "456";
            var hop = receipt.DeepClone().AsObject();
            hop["source_state_hash"] = prior.StateHash;
            hop["step_results"]![0]!["before_state_hash"] = prior.StateHash;
            hop["changed_facts"]![0]!["before"] = from;
            hop["changed_facts"]![0]!["after"] = to;
            if (scenario == "via_failed") hop["status"] = "blocked";
            ingress.Refresh(day, from);
            ingress.ObserveStorageReturn(state, first ? rank : new JsonObject(), hop);
        }
        if (scenario.StartsWith("via_", StringComparison.Ordinal))
        {
            if (scenario == "via_wrong_goal") rank["global_primary_budget_recovery"]!["reason"] = "emergency";
            if (scenario == "via_town_and_bus") Hop("Mountain", "Town", true);
            Hop("Town", scenario == "via_different_map" ? "Forest" : "BusStop", scenario != "via_town_and_bus");
            ingress.Refresh(day, "BusStop");
            Assert.False(ingress.CanResumeOnStorageReturn(origin));
            if (scenario == "via_blocked_final") receipt["status"] = "blocked";
            if (scenario == "via_interrupted")
            {
                var interrupted = receipt.DeepClone().AsObject();
                interrupted["option_id"] = "executor.wait_ticks";
                ingress.ObserveStorageReturn(origin, new JsonObject(), interrupted);
            }
            rank.Clear(); // The continuation ranking has no initial no-work marker.
        }
        if (scenario == "unmarked") rank.Clear();
        ingress.Refresh(day, "BusStop");
        ingress.ObserveStorageReturn(origin, rank, receipt);
        ingress.Refresh(scenario == "new_day" ? "tomorrow" : day, "Farm");
        Assert.Equal(expected, ingress.CanResumeOnStorageReturn(frame));
        ingress.ObserveStorageReturn(origin, rank, receipt);
        Assert.False(ingress.CanResumeOnStorageReturn(frame));
        Assert.False(ingress.TakeHomeArrival(frame));
    }

    [Theory]
    [InlineData("terrain")]
    [InlineData("terrain_bad_speed")]
    [InlineData("terrain_other_change")]
    [InlineData("terrain_wrong_evidence")]
    [InlineData("terrain_missing")]
    [InlineData("terrain_later_tick")]
    [InlineData("terrain_invalid_record")]
    [InlineData("terrain_inventory")]
    [InlineData("terrain_wrong_player")]
    [InlineData("terrain_pause")]
    [InlineData("terrain_pause_only")]
    [InlineData("terrain_pause_wrong_actor")]
    [InlineData("terrain_pause_wrong_session")]
    [InlineData("terrain_pause_unowned")]
    [InlineData("terrain_pause_epoch")]
    [InlineData("terrain_pause_real_menu")]
    [InlineData("terrain_pause_inventory")]
    [InlineData("terrain_pause_next_tick")]
    public void LastWorkMayRepriceOnceAcrossVerifiedMovementRefresh(string scenario) =>
        PrepareLastLeg(scenario, fieldWork: true);

    private static (NativeSaveIngressRecovery, SnapshotEnvelope) PrepareLastLeg(string scenario, bool fieldWork = false)
    {
        var ingress = new NativeSaveIngressRecovery();
        var before = Arrival(1510, false);
        var source = JsonSerializer.SerializeToNode(before, Json)!.AsObject();
        var day = QueueReplanFilter.SnapshotDayKey(source);
        ingress.Refresh(day, "Farm");
        ingress.Observe(day, JsonSerializer.SerializeToNode(new
        {
            global_primary_budget_recovery = new { reason = NativeSaveIngressRecovery.NoWorkReason },
            ranked_event_candidates = new[] { new { option_id = "recovery.stabilize_day",
                candidate_id = "recovery:native_save_boundary", parameters = Array.Empty<object>() } }
        })!.AsObject(), JsonSerializer.SerializeToNode(new { status = "pending", state_hash = before.StateHash,
            items = new[] { new { option_id = "executor.traverse_connector" } } })!.AsObject(), source);
        bool Invoke(string name, params object[] args) =>
            (bool)typeof(NativeSaveIngressRecovery).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(ingress, args)!;
        Assert.False(ingress.TakeHomeArrival(source));
        Assert.True(Invoke("TakeLastLegReview", before.StateHash, "FarmHouse", source));
        var id = fieldWork ? "tree" : "box";
        var terminal = fieldWork ? "executor.clear_obstacle" : "executor.place_storage";
        Assert.True(Invoke("BindReviewedWork", before.StateHash, id, terminal,
            fieldWork ? null! : ("Farm", 58, 17), new JsonArray()));
        var next = Arrival(scenario == "late" ? 2500 : 1520, false, scenario == "different_day" ? 5 : 4);
        var player = next.State["player"].Deserialize<JsonObject>()!;
        var free = scenario == "same_bag" ? 0 : 1;
        player["inventory_capacity"] = JsonSerializer.SerializeToNode(new
        {
            status = "available", value = new { empty_slots = free, has_empty_slot = free > 0 }
        });
        next.State["player"] = JsonSerializer.SerializeToElement(player);
        next.State["farm"] = JsonSerializer.SerializeToElement(new
        {
            material_inventory_graph = new
            {
                status = "available", value = new MaterialInventoryGraph
                {
                    PlayerId = scenario == "other_owner" ? 456 : 123,
                    InventoryNodes = [new() { InventoryKind = "chest", SupplyState = "available",
                        LocationId = scenario == "other_map" ? "Forest" : "Farm", TileX = 58,
                        TileY = scenario == "other_chest" ? 18 : 17, ActorUseAuthorized = scenario != "inaccessible",
                        Capacity = scenario == "full" ? 0 : 36 }]
                }
            }
        });
        var terrain = scenario.StartsWith("terrain", StringComparison.Ordinal);
        void Speed(int temporary, int scalar)
        {
            player["movement_timing_context"] = JsonSerializer.SerializeToNode(new
            {
                status = "available", value = new
                {
                    projection_status = "exact_current_player_native_cardinal_movement_context",
                    base_speed_now = 5, added_speed_now = 0, riding_horse_now = false,
                    temporary_speed_buff_now = temporary, current_native_on_foot_speed_scalar = scalar
                }
            });
            next.State["player"] = JsonSerializer.SerializeToElement(player);
            next.StateHash = SnapshotHash.ComputeStateHash(next.State);
        }
        void Pause(bool active)
        {
            var m = player["movement_timing_context"]!["value"]!.AsObject();
            m["player_id"] = "123";
            m["game_unique_id"] = "456789";
            m["game_paused"] = active;
            m["native_control_gate_open"] = !active;
            m["route_timing_ready_now"] = !active;
            m["player_can_move_now"] = true;
            m["player_using_tool_now"] = false;
            m["player_freeze_pause"] = 0;
            foreach (var field in new[] { "dialogue_up", "global_fade", "freeze_controls", "is_warping",
                         "current_event_active", "event_up", "immobilizing_buff_19_active" })
                m[field] = field == "dialogue_up" && scenario == "terrain_pause_real_menu";
            m["executor_owned_idle_pause"] = active ? JsonSerializer.SerializeToNode(new
            {
                schema_version = "executor_owned_idle_pause.v1", applied = true,
                owner_mod_id = scenario == "terrain_pause_unowned" ? "Other" : "StardewAI.RuntimeTestHarness",
                release_policy = "release_before_pending_execution_update",
                player_id = scenario == "terrain_pause_wrong_actor" ? "999" : "123",
                game_unique_id = scenario == "terrain_pause_wrong_session" ? "888" : "456789",
                pause_epoch = scenario == "terrain_pause_epoch" ? 0 : 158
            }) : null;
            next.State["player"] = JsonSerializer.SerializeToElement(player);
            next.StateHash = SnapshotHash.ComputeStateHash(next.State);
        }
        var pause = scenario.StartsWith("terrain_pause", StringComparison.Ordinal);
        if (terrain)
        {
            Speed(0, 5);
            if (pause) Pause(false);
        }
        else next.StateHash = SnapshotHash.ComputeStateHash(next.State);
        var recorded = JsonSerializer.Serialize(next, Json);
        var path = Path.Combine(Path.GetTempPath(), $"placement-{Guid.NewGuid():N}.json");
        var after = scenario == "stale" ? "old" : next.StateHash;
        var option = scenario == "walk_only" ? "executor.move_to_tile" : terminal;
        ingress.ObserveLocalWork(JsonSerializer.SerializeToNode(new
        {
            source_state_hash = before.StateHash, after_state_hash = after, selected_candidate_id = id,
            selected_queue_decision_complete = true, selected_candidate_completed = true, queue_progress_verified = true,
            status = "applied", option_id = option, primitive_verification_status = "verified", after_snapshot_fresh = true,
            step_results = new[] { new { option_id = option, status = "applied", primitive_verification_status = "verified",
                after_snapshot_fresh = true, effective_selected_candidate_id = id, selected_queue_candidate_completed = true,
                before_state_hash = before.StateHash, after_state_hash = after } }
        })!.AsObject(), path);
        try
        {
            if (terrain)
            {
                if (scenario == "terrain_other_change") player["tile_x"] = 77;
                if (scenario == "terrain_inventory") player["inventory"] = new JsonArray(1);
                if (scenario == "terrain_wrong_player") next.PlayerId!.Value = "456";
                if (scenario == "terrain_pause_inventory") player["inventory"] = new JsonArray(1);
                if (scenario == "terrain_pause_only") Speed(0, 5);
                else Speed(-1, scenario == "terrain_bad_speed" ? 2 : 4);
                if (pause) Pause(true);
                if (scenario == "terrain_pause_next_tick") next.GameTick++;
                if (scenario == "terrain_stale_hash") next.StateHash = after;
                if (scenario == "terrain_later_tick") next.GameTick++;
                if (scenario == "terrain_invalid_record") recorded = "{";
                if (scenario != "terrain_missing")
                    File.WriteAllText(path, scenario == "terrain_wrong_evidence" ? JsonSerializer.Serialize(next, Json) : recorded);
            }
            var frame = JsonSerializer.SerializeToNode(next, Json)!.AsObject();
            if (fieldWork)
            {
                Assert.False(ingress.CanResumeAfterStorage(frame));
                bool Review() => Invoke("TakeLastLegReview", next.StateHash, "FarmHouse", frame);
                Assert.Equal(scenario is "terrain" or "terrain_pause" or "terrain_pause_only", Review());
                Assert.False(Review());
                return (ingress, next);
            }
            Assert.Equal(scenario is "ready" or "terrain", ingress.CanResumeAfterStorage(frame));
            Assert.False(ingress.CanResumeAfterStorage(frame));
            Assert.Equal(next.StateHash, (string?)frame["state_hash"]);
            return (ingress, next);
        }
        finally
        {
            if (terrain && File.Exists(path)) File.Delete(path);
        }
    }
}
