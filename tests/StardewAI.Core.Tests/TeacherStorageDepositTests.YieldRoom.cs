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
}
