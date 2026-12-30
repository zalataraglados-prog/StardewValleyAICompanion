using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed partial class TeacherStorageDepositTests
{
    [Theory]
    [InlineData("(O)92", -81, -1, "", true)]
    [InlineData("(O)684", -28, -300, "", true)]
    [InlineData("(O)334", -15, -300, "", true)]
    [InlineData("(O)16", -81, -300, "", false)]
    [InlineData("(O)92", -81, 5, "", false)]
    [InlineData("(O)92", -16, -1, "", false)]
    [InlineData("(O)92", -81, -1, "space", false)]
    [InlineData("(O)92", -81, -1, "claimed", false)]
    [InlineData("(O)92", -81, -1, "protected", false)]
    [InlineData("(O)92", -81, -1, "quest", false)]
    [InlineData("(O)92", -81, -1, "version", false)]
    [InlineData("(O)92", -81, -1, "changed", false)]
    [InlineData("(O)92", -81, -1, "unknown_tags", false)]
    [InlineData("(O)92", -81, -1, "unknown_food", false)]
    [InlineData("(O)92", -81, -1, "building_first", true)]
    public void RecurringInputsReleaseOnlyAnUnreservedFullBagSlot(
        string id, int category, int edibility, string condition, bool expected)
    {
        var snap = Snapshot(condition);
        snap.GameVersion = condition == "version" ? "unknown" : "1.6.15";
        var farm = JsonSerializer.SerializeToNode(snap.State["farm"])!;
        var slots = farm["material_inventory_graph"]!["value"]!["inventory_nodes"]![0]!["slots"]!.AsArray();
        var player = JsonSerializer.SerializeToNode(snap.State["player"])!;
        var inventory = player["inventory"]!["value"]!.AsArray();
        if (condition == "building_first")
        {
            // Keep the original 40 stone as a larger stack in another slot.
            slots[1] = slots[0]!.DeepClone();
            inventory[1] = inventory[0]!.DeepClone();
            slots[1]!["slot_index"] = 0;
            inventory[1]!["slot_index"] = 0;
        }
        var tag = category switch { -15 => "category_metal_resources", -28 => "category_monster_loot", _ => "category_greens" };
        foreach (var row in new[] { slots[0]!, inventory[0]! })
        {
            row["qualified_item_id"] = id;
            row["stack"] = 2;
            row["context_tags"] = new JsonArray(tag);
        }
        slots[0]!["context_tags_projection_status"] = condition == "unknown_tags" ? "unavailable" : "exact_item_get_context_tags";
        slots[0]!["edibility"] = edibility;
        if (condition == "unknown_food") slots[0]!["edibility_projection_status"] = "unavailable";
        inventory[0]!["category"] = category;
        inventory[0]!["object_quest_item"] = condition == "quest";
        inventory[0]!["special_item"] = false;
        inventory[0]!["object_big_craftable"] = false;
        if (condition == "changed") inventory[0]!["stack"] = 1;
        snap.State["farm"] = JsonSerializer.SerializeToElement(farm);
        snap.State["player"] = JsonSerializer.SerializeToElement(player);
        snap.StateHash = SnapshotHash.ComputeStateHash(snap.State);
        var ledger = new StrategyCommitmentLedger { LedgerId = "storage" };
        if (condition == "claimed")
            ledger.MaterialReservations = [new() { NodeId = "player:1", SlotIndex = 2, QualifiedItemId = id }];
        var options = new CandidateOptionAvailabilityEvaluator()
            .EvaluateForAutonomousRuntimePlanning(snap, [], ledger, prepareStorage: true);
        var rows = new EventCandidateRanker().Rank(new(), options)
            .Where(c => c.Kind == "transfer_inventory_item" && c.Available).ToArray();
        if (!expected)
        {
            Assert.Empty(rows);
            return;
        }
        var rowToStore = Assert.Single(rows);
        Assert.Equal(condition == "building_first" ? "(O)390" : id, rowToStore.QualifiedItemId);
        Assert.Equal(condition == "building_first" ? 40 : 2, rowToStore.Quantity);
        var plan = new DailyPlanCompiler().Compile([rowToStore], snap.StateHash);
        Assert.Equal("pending", new ActionQueueCompiler().Compile(plan, snap, ledger).Status);
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("other_stack", false)]
    [InlineData("quality", false)]
    [InlineData("other_map", false)]
    [InlineData("different_item", false)]
    [InlineData("ambiguous_quality", false)]
    [InlineData("partial", false)]
    [InlineData("departure", false)]
    public void OnlyTheMatchingWholeStackMayWaitForItsOwnHomewardPickup(string change, bool expected)
    {
        var available = new CandidateOptionAvailabilityEvaluator().EvaluateForAutonomousRuntimePlanning(
            Snapshot(), [], new StrategyCommitmentLedger { LedgerId = "storage" }, prepareStorage: true);
        var transfer = Assert.Single(new EventCandidateRanker().Rank(new(), available)
            .Where(c => c.Kind == "transfer_inventory_item" && c.Available));
        Assert.False(DailyPlanCompiler.CanPrecedeWithLocalDrop(transfer));
        var drop = new EventCandidate
        {
            Kind = "pickup_debris_item", Available = true, Quantity = 1,
            LocationId = change == "other_map" ? "Town" : "Farm",
            QualifiedItemId = change == "different_item" ? "(O)388" : "(O)390",
            Parameters =
            [
                new() { Name = "inventory_item_total_before", Value = change == "other_stack" ? "42" : "40" },
                new() { Name = "item_quality", Value = change == "quality" ? "1" : "0" }
            ]
        };
        if (change == "ambiguous_quality") drop.Parameters = [.. drop.Parameters, drop.Parameters[1]];
        if (change == "partial") transfer.Parameters.Single(p => p.Name == "quantity").Value = "39";
        if (change == "departure")
            transfer.Parameters.Single(p => p.Name == "grandpa_storage_support").Value = "reserve_entry_work_slot";
        Assert.Equal(expected, DailyPlanCompiler.CanPrecedeWithLocalDrop(transfer, drop));
    }
}
