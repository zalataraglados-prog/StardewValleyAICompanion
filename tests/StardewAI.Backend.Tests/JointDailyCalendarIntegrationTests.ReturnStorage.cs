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
        Assert.True(Invoke("TakeLastLegReview", before.StateHash, "FarmHouse"));
        Assert.True(Invoke("BindWork", before.StateHash, "box", "executor.place_storage", ("Farm", 58, 17)));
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
        next.StateHash = SnapshotHash.ComputeStateHash(next.State);
        var after = scenario == "stale" ? "old" : next.StateHash;
        var option = scenario == "walk_only" ? "executor.move_to_tile" : "executor.place_storage";
        ingress.ObserveLocalWork(JsonSerializer.SerializeToNode(new
        {
            source_state_hash = before.StateHash, after_state_hash = after, selected_candidate_id = "box",
            selected_queue_decision_complete = true, selected_candidate_completed = true, queue_progress_verified = true,
            status = "applied", option_id = option, primitive_verification_status = "verified", after_snapshot_fresh = true,
            step_results = new[] { new { option_id = option, status = "applied", primitive_verification_status = "verified",
                after_snapshot_fresh = true, effective_selected_candidate_id = "box", selected_queue_candidate_completed = true,
                before_state_hash = before.StateHash, after_state_hash = after } }
        })!.AsObject());
        var frame = JsonSerializer.SerializeToNode(next, Json)!.AsObject();
        Assert.Equal(scenario == "ready", ingress.CanResumeAfterStorage(frame));
        Assert.False(ingress.CanResumeAfterStorage(frame));
    }
}
