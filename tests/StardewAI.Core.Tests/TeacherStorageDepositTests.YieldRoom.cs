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
    [InlineData("tree", "(O)309")]
    [InlineData("exact_clear", "(O)309")]
    [InlineData("other_material", "(O)771")]
    [InlineData("no_work", "(O)390")]
    [InlineData("blocked", "(O)390")]
    [InlineData("remote", "(O)390")]
    [InlineData("one_output", "(O)390")]
    [InlineData("too_many", "(O)390")]
    [InlineData("wrong_quality", "(O)390")]
    [InlineData("bad_json", "(O)390")]
    [InlineData("another_pile", "(O)390")]
    [InlineData("mixed_reasons", "(O)390")]
    [InlineData("crop", "(O)390")]
    [InlineData("no_seed_tag", "(O)390")]
    [InlineData("stale_seed", "(O)390")]
    // An unreadable order already protects every stack, including stone.
    [InlineData("unknown_orders", null)]
    [InlineData("delivery", "(O)390")]
    [InlineData("donation", "(O)390")]
    [InlineData("claimed", null)]
    public void YieldRoomPreservesTheOnlyUsefulStackWithoutSpendingProtectedStock(string change, string? expected)
    {
        var snap = Snapshot();
        snap.GameVersion = "1.6.15";
        static JsonNode Field(object value) => JsonSerializer.SerializeToNode(new { status = "available", value })!;
        var farm = JsonSerializer.SerializeToNode(snap.State["farm"])!;
        var slots = farm["material_inventory_graph"]!["value"]!["inventory_nodes"]![0]!["slots"]!.AsArray();
        var player = JsonSerializer.SerializeToNode(snap.State["player"])!;
        var bag = player["inventory"]!["value"]!.AsArray();
        const string seed = "(O)309";
        const string protectedSeed = "plantable_seed_requires_explicit_surplus_authorization";
        foreach (var items in new[] { slots, bag })
        {
            if (change == "another_pile")
            {
                items[2] = items[0]!.DeepClone();
                items[2]!["slot_index"] = 1;
            }
            items[1] = items[0]!.DeepClone();
            var alternative = items[1]!;
            alternative["slot_index"] = 0;
            alternative["qualified_item_id"] = change == "other_material" ? "(O)771" : seed;
            alternative["stack"] = 70;
            if (change == "other_material") continue;
            alternative["context_tags_projection_status"] = "exact_item_get_context_tags";
            alternative["context_tags"] = JsonSerializer.SerializeToNode(new[] {
                "category_seeds", change == "no_seed_tag" ? "item_type_seeds" : "tree_seed_item"
            });
            if (items != bag) continue;
            alternative["category"] = -74;
            alternative["object_quest_item"] = false;
            alternative["object_big_craftable"] = false;
            alternative["special_item"] = false;
            alternative["protected_from_auto_sell"] = true;
            alternative["auto_sell_protection_reasons"] = JsonSerializer.SerializeToNode(
                change == "mixed_reasons" ? new[] { protectedSeed, "other" } : new[] { protectedSeed });
        }
        player["seed_inventory"] = Field(new[] { new { slot_index = 0, qualified_item_id = seed, quality = 0,
            stack = change == "stale_seed" ? 69 : 70, crop_catalog_match = change == "crop" } });
        snap.State["player"] = JsonSerializer.SerializeToElement(player);
        snap.State["farm"] = JsonSerializer.SerializeToElement(farm);
        snap.State["quests"] = JsonSerializer.SerializeToElement(new
        {
            active_quests = Field(new[] { new { accepted = true, completed = false,
                per_type_fields = new { available = true, item_id = change == "delivery" ? "309" : "24" } } }),
            special_orders = change == "unknown_orders" ? null : Field(Array.Empty<object>())
        });
        snap.State["world_progress"] = JsonSerializer.SerializeToElement(new
        {
            community_center = Field(new { bundle_rows = change == "donation" ? new object[] {
                new { donation_candidates = new[] { new { inventory_slot_index = 0, qualified_item_id = seed } } }
            } : [] })
        });
        snap.StateHash = SnapshotHash.ComputeStateHash(snap.State);
        var ledger = new StrategyCommitmentLedger { LedgerId = "storage" };
        if (change == "claimed")
            ledger.MaterialReservations = [new() { NodeId = "player:1", SlotIndex = 0, QualifiedItemId = seed }];
        var drops = new[] { "(O)390", "(O)388", "(O)92" }.Take(change switch
            { "one_output" => 1, "too_many" => 3, _ => 2 }).Select(id => new
            { qualifiedItemId = id, quality = change == "wrong_quality" ? 1 : 0, quantityMin = 6 });
        var job = new EventCandidate
        {
            Kind = "clear_obstacle_tile", Available = change != "no_work",
            LocationId = change == "remote" ? "Forest" : "Farm",
            BlockReasons = change == "blocked" ? ["reserved"] : [],
            Parameters = [
                new() { Name = change == "exact_clear" ? "clear_output_items_json" :
                    "tree_chop_guaranteed_minimum_outputs_json", Value = change == "bad_json" ? "?" : JsonSerializer.Serialize(drops) },
                new() { Name = "clear_output_projection_status", Value = "exact" }
            ]
        };
        var available = new OptionAvailabilityEnvelope { StateHash = snap.StateHash, Options = [
            new() { OptionId = "inventory.transfer_item" },
            new() { OptionId = "foraging.chop_wild_tree", EventCandidates = [job] }
        ] };
        var success = new CandidateOptionAvailabilityEvaluator().TryOfferStorageDeposit(snap, ledger, available);
        Assert.Equal(expected != null, success);
        if (expected == null) return;
        var row = Assert.Single(new EventCandidateRanker().Rank(new(), available)
            .Where(r => r.Kind == "transfer_inventory_item" && r.Available));
        Assert.Equal(expected, row.QualifiedItemId);
        Assert.Equal(expected == "(O)390" ? 40 : 70, row.Quantity);
        var plan = new DailyPlanCompiler().Compile([row], snap.StateHash);
        Assert.Equal("pending", new ActionQueueCompiler().Compile(plan, snap, ledger).Status);
    }

    [Theory]
    [InlineData("full", true)]
    [InlineData("remaining", true)]
    [InlineData("enough", false)]
    [InlineData("unknown", false)]
    [InlineData("blocked", false)]
    [InlineData("another_map", false)]
    [InlineData("one_stack_only", false)]
    [InlineData("small_chest", false)]
    [InlineData("locked", false)]
    [InlineData("full_walk", true)]
    [InlineData("reserved", false)]
    [InlineData("no_second_walk", false)]
    [InlineData("merge_later", true)]
    [InlineData("merge_later_short", false)]
    [InlineData("merge_later_quality", false)]
    [InlineData("merge_later_locked", false)]
    [InlineData("merge_and_one_new", true)]
    [InlineData("merge_both", true)]
    [InlineData("competing_piles", false)]
    [InlineData("competing_far", true)]
    [InlineData("shared_room", true)]
    [InlineData("unknown_commitments", false)]
    [InlineData("donate_second", false)]
    public void ReleaseOnlyTheSpaceRequiredByTheSameLocalJob(string change, bool offer)
    {
        var sameItem = change is "shared_room" or "competing_piles" or "competing_far";
        var empty = change switch
        {
            "remaining" or "no_second_walk" or "merge_later" or "merge_later_short" or
                "merge_later_quality" or "merge_later_locked" => 1,
            "enough" => 2,
            _ => 0
        };
        var snap = Snapshot(change is "locked" or "merge_later_locked" ? "locked" : "");
        snap.GameVersion = "1.6.15";
        static JsonNode Field(object value) => JsonSerializer.SerializeToNode(new { status = "available", value })!;
        var farm = JsonSerializer.SerializeToNode(snap.State["farm"])!;
        var nodes = farm["material_inventory_graph"]!["value"]!["inventory_nodes"]!.AsArray();
        var slots = nodes[0]!["slots"]!.AsArray();
        if (change == "small_chest") foreach (var chest in nodes.Skip(1)) chest!["capacity"] = 1;
        var player = JsonSerializer.SerializeToNode(snap.State["player"])!;
        if (change is "full_walk" or "no_second_walk") player["tile_x"]!["value"] = 3;
        var bag = player["inventory"]!["value"]!.AsArray();
        var seedRows = new JsonArray();
        for (var n = 0; n < 2; n++)
        {
            int index = n == 0 ? 2 : 0;
            var id = n == 0 || sameItem ? "(O)309" : "(O)311";
            var stack = n == 0 ? 2 : 6;
            var item = slots[0]!.DeepClone();
            item["slot_index"] = index;
            item["qualified_item_id"] = id;
            item["stack"] = stack;
            item["context_tags_projection_status"] = "exact_item_get_context_tags";
            item["context_tags"] = new JsonArray("category_seeds", "tree_seed_item");
            slots[n] = item.DeepClone();
            item["category"] = -74;
            item["object_quest_item"] = false;
            item["object_big_craftable"] = false;
            item["special_item"] = false;
            item["protected_from_auto_sell"] = true;
            item["auto_sell_protection_reasons"] = new JsonArray("plantable_seed_requires_explicit_surplus_authorization");
            bag[n] = item;
            seedRows.Add(new { slot_index = index, qualified_item_id = id, quality = 0, stack,
                crop_catalog_match = n == 1 && change == "one_stack_only" });
        }
        if (change.StartsWith("merge_", StringComparison.Ordinal) || sameItem)
        {
            // Two identical stacks can also share a single empty slot in the far chest.
            var near = nodes[1]!;
            nodes[2]!["capacity"] = 1;
            near["capacity"] = change is "merge_and_one_new" or "merge_both" ? 2 : 1;
            var stored = near["slots"]!.AsArray();
            stored[0]!["qualified_item_id"] = sameItem ? "(O)309" : "(O)311";
            stored[0]!["stack"] = change switch
            {
                "merge_later_short" => 994,
                "shared_room" => 991,
                _ => 993
            };
            if (change == "competing_piles") nodes[2]!["slots"] = stored.DeepClone();
            if (change == "merge_later_quality") stored[0]!["quality"] = 1;
            if (change == "merge_both")
            {
                var other = stored[0]!.DeepClone();
                other["slot_index"] = 1;
                other["qualified_item_id"] = "(O)309";
                stored.Add(other);
            }
        }
        foreach (var items in new[] { slots, bag })
            while (items.Count > 12 - empty) items.RemoveAt(items.Count - 1);
        player["inventory_capacity"] = Field(new { max_items = 12, empty_slots = empty,
            occupied_item_stacks = 12 - empty, has_empty_slot = empty > 0 });
        player["seed_inventory"] = Field(seedRows);
        if (change != "unknown_commitments")
        {
            snap.State["quests"] = JsonSerializer.SerializeToElement(new
            {
                active_quests = Field(Array.Empty<object>()), special_orders = Field(Array.Empty<object>())
            });
            snap.State["world_progress"] = JsonSerializer.SerializeToElement(new
            {
                community_center = Field(new { bundle_rows = change == "donate_second" ? new object[] {
                    new { donation_candidates = new[] { new { inventory_slot_index = 0, qualified_item_id = "(O)311" } } }
                } : [] })
            });
        }
        snap.State["player"] = JsonSerializer.SerializeToElement(player);
        snap.State["farm"] = JsonSerializer.SerializeToElement(farm);
        snap.StateHash = SnapshotHash.ComputeStateHash(snap.State);
        var ledger = new StrategyCommitmentLedger { LedgerId = "storage" };
        if (change == "reserved")
            ledger.MaterialReservations = [new() { NodeId = "player:1", SlotIndex = 0, QualifiedItemId = "(O)311" }];
        var drops = new[] { "(O)388", "(O)92" }.Select(id => new { qualifiedItemId = id, quality = 0, quantityMin = 6 });
        var job = new EventCandidate
        {
            Kind = "clear_obstacle_tile", Available = change != "blocked", LocationId = change == "another_map" ? "Forest" : "Farm",
            Parameters = [new() { Name = "tree_chop_guaranteed_minimum_outputs_json",
                Value = change == "unknown" ? "?" : JsonSerializer.Serialize(drops) }]
        };
        var available = new OptionAvailabilityEnvelope { StateHash = snap.StateHash, Options = [
            new() { OptionId = "inventory.transfer_item" },
            new() { OptionId = "foraging.chop_wild_tree", EventCandidates = [job] }
        ] };
        Assert.Equal(offer, new CandidateOptionAvailabilityEvaluator().TryOfferStorageDeposit(snap, ledger, available));
        if (!offer) return;
        var row = Assert.Single(new EventCandidateRanker().Rank(new(), available)
            .Where(r => r.Kind == "transfer_inventory_item" && r.Available));
        Assert.Equal(change == "merge_later" ? "(O)311" : "(O)309", row.QualifiedItemId);
        Assert.Equal(change == "merge_later" ? 6 : 2, row.Quantity);
        Assert.Equal(change == "competing_far" ? 8 : 4, row.TileX);
        var plan = new DailyPlanCompiler().Compile([row], snap.StateHash);
        Assert.Equal("pending", new ActionQueueCompiler().Compile(plan, snap, ledger).Status);
    }
}
