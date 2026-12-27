using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed partial class CrabPotSupplyMainlineTests
{
    [Fact]
    public void MissingInfrastructureBuysOneExactFishShopCrabPot()
    {
        var snapshot = Snapshot(
            supplyQualifiedItemId: "(O)710",
            baitRequired: false,
            includeStock: true);
        var availability = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, new[] { "fishing.collect_crab_pots" });
        var candidate = Assert.Single(
            Assert.Single(availability.Options).EventCandidates);

        Assert.True(candidate.Available, string.Join(";", candidate.BlockReasons));
        Assert.Equal("buy_shop_item", candidate.Kind);
        Assert.Equal("FishShop", candidate.ShopId);
        Assert.Equal("(O)710", candidate.QualifiedItemId);
        Assert.Equal(1500, candidate.UnitPrice);
        AssertParameter(
            candidate.Parameters,
            "continuation.option_id",
            "fishing.collect_crab_pots");
        AssertParameter(
            candidate.Parameters,
            "continuation.crab_pot_supply_kind",
            "crab_pot");

        var ranked = new EventCandidateRanker().Rank(
            new BaselineTrainingReport(),
            availability,
            "goal.fishing.complete_master_angler");
        var plan = new DailyPlanCompiler().Compile(ranked, snapshot.StateHash);
        Assert.Equal(
            new[] { "buy_shop_item", "close_menu" },
            plan.Steps.Select(step => step.Kind));
        Assert.All(plan.Steps, step => Assert.Contains(
            step.Parameters,
            parameter => parameter.Name == "continuation.option_id" &&
                parameter.Value == "fishing.collect_crab_pots"));
    }

    [Fact]
    public void MissingBaitIsPurchasedBeforeRemotePotService()
    {
        var snapshot = Snapshot(
            supplyQualifiedItemId: "(O)685",
            baitRequired: true,
            includeStock: true);
        var candidate = Assert.Single(Assert.Single(
                new CandidateOptionAvailabilityEvaluator()
                    .Evaluate(
                        snapshot,
                        new[] { "fishing.collect_crab_pots" })
                    .Options)
            .EventCandidates);

        Assert.True(candidate.Available, string.Join(";", candidate.BlockReasons));
        Assert.Equal("buy_shop_item", candidate.Kind);
        Assert.Equal("(O)685", candidate.QualifiedItemId);
        Assert.Equal(5, candidate.UnitPrice);
        AssertParameter(
            candidate.Parameters,
            "continuation.crab_pot_supply_kind",
            "bait");
    }

    [Fact]
    public void MissingFishShopStockFailsClosed()
    {
        var snapshot = Snapshot(
            supplyQualifiedItemId: "(O)710",
            baitRequired: false,
            includeStock: false);
        var option = Assert.Single(new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, new[] { "fishing.collect_crab_pots" })
            .Options);

        Assert.False(option.Available);
        Assert.DoesNotContain(
            option.EventCandidates,
            candidate => candidate.Available &&
                candidate.Kind == "buy_shop_item");
    }

    [Fact]
    public void UnavailableInventoryBlocksTheEntireVisitUpstream()
    {
        var options = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(VisitSnapshot("stale_inventory"), ["fishing.collect_crab_pots"]);
        var option = Assert.Single(options.Options);
        Assert.False(option.Available);
        Assert.Contains("missing_required_state", option.BlockingReasons);
        Assert.Contains("required_fact_status_denied", option.BlockingReasons);
        Assert.Empty(option.EventCandidates);
    }

    [Theory]
    [InlineData("ready", 3)]
    [InlineData("one_slot", 2)]
    [InlineData("cash_short", 2)]
    [InlineData("unknown_need", 2)]
    [InlineData("free_bait", 2)]
    [InlineData("already_held", 2)]
    [InlineData("ambiguous", 2)]
    [InlineData("trade", 2)]
    [InlineData("cost_changed", 2)]
    [InlineData("short_window", 2)]
    [InlineData("no_close_budget", 0)]
    public void ShopVisitChargesBothOrdersAndOneCloseOnlyForAConfirmedFirstUse(string scenario, int expected)
    {
        var snapshot = VisitSnapshot(scenario);
        var availability = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, ["fishing.collect_crab_pots"]);
        var candidate = Assert.Single(new EventCandidateRanker().Rank(
            new BaselineTrainingReport(), availability, "goal.fishing.complete_master_angler"));
        var minutes = scenario switch { "no_close_budget" => 1, "short_window" => 2, _ => 3 };
        var plan = new DailyPlanCompiler().CompileWithPrimaryGoal([candidate], snapshot.StateHash,
            1000, [], [candidate.CandidateId], availableMinutes: minutes);
        Assert.Equal(expected, plan.Steps.Length);
        if (expected == 0) return;
        Assert.Equal("close_menu", plan.Steps[^1].Kind);
        Assert.Equal(minutes - expected, Assert.Single(plan.CandidateAudit).RemainingMinutesAfter);
        AssertParameter(plan.Steps[0].Parameters, "expected_stock_id", "(O)710");
        if (expected != 3) return;
        AssertParameter(plan.Steps[1].Parameters, "expected_stock_id", "(O)685");
        AssertParameter(plan.Steps[1].Parameters, "continuation.crab_pot_supply_kind", "bait");
        Assert.Equal(3, plan.Steps.Select(step => step.StepId).Distinct().Count());
        var queue = new ActionQueueCompiler().Compile(plan, snapshot);
        Assert.Equal("pending", queue.Status);
        Assert.Equal(["executor.buy_shop_item", "executor.buy_shop_item", "executor.close_menu"],
            queue.Items.Select(item => item.OptionId));
    }

    [Theory]
    [InlineData("one_left", false, 1)]
    [InlineData("one_left", true, 1)]
    [InlineData("two_left", false, 2)]
    [InlineData("two_left", true, 2)]
    [InlineData("one_slot", false, 1)]
    [InlineData("one_slot", true, 1)]
    [InlineData("can_stack", false, 2)]
    [InlineData("can_stack", true, 2)]
    [InlineData("full_stack", false, 1)]
    [InlineData("full_stack", true, 1)]
    [InlineData("other_quality", false, 1)]
    [InlineData("other_quality", true, 1)]
    [InlineData("two_per_purchase", false, 1)]
    [InlineData("two_per_purchase", true, 1)]
    [InlineData("short_by_one", false, 2)]
    [InlineData("two_slots", false, 2)]
    [InlineData("funded", false, 3)]
    public void JointShopVisitPricesAcceptedLinesBeforeAnotherOrder(string scenario, bool reverse, int expected)
    {
        var finite = scenario is "one_left" or "two_left";
        var independent = scenario is "short_by_one" or "two_slots" or "funded";
        var baitStack = scenario switch
        {
            "can_stack" or "two_per_purchase" or "other_quality" => 998,
            "full_stack" => 999,
            _ => 0
        };
        var slots = finite || scenario == "two_slots" ? 2 : independent ? 3 : 1;
        var balance = scenario == "short_by_one" ? 1754 : 5000;
        var snapshot = VisitSnapshot("ready");
        var state = JsonSerializer.SerializeToNode(snapshot.State)!;
        var player = state["player"]!;
        player["money"] = Field(balance);
        player["location_id"] = Field("FishShop");
        player["fishing_level"] = Field(3);
        player["inventory_capacity"] = Field(JsonSerializer.SerializeToNode(new
        {
            empty_slots = slots, has_empty_slot = true, max_items = 12, occupied_item_stacks = 12 - slots
        })!);
        player["inventory"] = Field(JsonSerializer.SerializeToNode(Enumerable.Range(0, 12 - slots).Select(i => new
        {
            slot_index = i, quality = i == 0 && scenario == "other_quality" ? 1 : 0,
            is_empty = false, maximum_stack_size = 999,
            qualified_item_id = i == 0 && baitStack > 0 ? "(O)685" : "(O)390",
            stack = i == 0 && baitStack > 0 ? baitStack : 999
        }))!);
        var stock = state["menus"]!["shop_stock"]!["value"]!;
        var entries = stock["entries"]!.AsArray();
        if (scenario == "two_per_purchase") entries[1]!["stack"] = 2;
        if (finite)
        {
            // Two independent requests for the same unsynchronised finite row.
            entries.RemoveAt(1);
            entries[0]!["stock"] = scenario == "one_left" ? 1 : 2;
            entries[0]!["infinite_stock"] = false;
            entries[0]!["synced_key"] = null;
            entries[0]!["limited_stock_mode"] = "None";
        }
        if (independent)
        {
            var other = entries[1]!.DeepClone();
            other["item_id"] = "219";
            other["qualified_item_id"] = "(O)219";
            other["synced_key"] = "(O)219";
            other["display_name"] = "Trout Soup";
            other["price"] = 250;
            other["total_price_for_one_purchase"] = 250;
            entries.Add(other);
        }
        foreach (var row in entries) row!["currency_balance"] = balance;
        stock["entry_count"] = entries.Count;
        state["time"]!["season"] = Field("spring");
        player["seed_inventory"] = Field(new JsonArray());
        state["farm"] = new JsonObject { ["crop_catalog"] = Field(new JsonArray()) };
        snapshot.State = state.Deserialize<Dictionary<string, JsonElement>>()!;
        snapshot.StateHash = SnapshotHash.ComputeStateHash(snapshot.State);

        var options = new CandidateOptionAvailabilityEvaluator().Evaluate(snapshot,
            ["economy.buy_supplies", CrabPotSupplyIdentity.OptionId], includeExecutorCalibrationOptions: false);
        var ranked = new EventCandidateRanker().Rank(new(), options);
        var first = Assert.Single(ranked, c => c.OptionId == "economy.buy_supplies" &&
            c.QualifiedItemId == (independent ? "(O)219" : "(O)710"));
        var second = Assert.Single(ranked, c => finite || independent
            ? c.OptionId == CrabPotSupplyIdentity.OptionId
            : c.OptionId == "economy.buy_supplies" && c.QualifiedItemId == "(O)685");
        if (reverse) (first, second) = (second, first);
        var plan = new DailyPlanCompiler().CompileJointRequest(new DailyPlanCompileRequest
        {
            StateHash = snapshot.StateHash, UseJointCalendar = true, RankedEventCandidates = [second, first],
            RequiredCandidateIds = [first.CandidateId], PrimaryCandidateIds = [second.CandidateId]
        }, snapshot, 1000, 60, 270);
        var buys = plan.Steps.Where(s => s.Kind == "buy_shop_item").ToArray();
        Assert.Equal(expected, buys.Length);
        if (expected == 1)
            Assert.Contains(finite ? "shop_batch_stock_exhausted" : "shop_batch_inventory_full",
                plan.CandidateAudit.Single(a => a.CandidateId == second.CandidateId).Reasons);
        Assert.Equal(Math.Min(expected, 2), plan.Steps.Count(s => s.Kind == "close_menu"));
        AssertParameter(buys[0].Parameters, "qualified_item_id", first.QualifiedItemId);
        if (expected > 1) AssertParameter(buys[1].Parameters, "qualified_item_id", second.QualifiedItemId);
        if (expected == 3) AssertParameter(buys[2].Parameters, "visit.dependency", "first_use");
        Assert.Equal(60 - plan.Steps.Length, plan.CandidateAudit.Last().RemainingMinutesAfter);
        Assert.Equal("pending", new ActionQueueCompiler().Compile(plan, snapshot).Status);
    }

    internal static SnapshotEnvelope VisitSnapshot(string scenario)
    {
        var snapshot = Snapshot("(O)710", false, true);
        var state = JsonSerializer.SerializeToNode(snapshot.State)!.AsObject();
        var player = state["player"]!;
        player["inventory_capacity"] = Field(new JsonObject { ["empty_slots"] = scenario == "one_slot" ? 1 : 2 });
        var placement = player["crab_pot_placement"]!["value"]!;
        if (scenario != "unknown_need") placement["initial_needs_bait"] = true;
        if (scenario == "stale_inventory") player["inventory"]!["status"] = "unavailable";
        placement["owner_has_luremaster"] = scenario == "free_bait";
        if (scenario == "already_held")
            player["inventory"]!["value"]!.AsArray().Add(new JsonObject
                { ["qualified_item_id"] = "(O)BaitDeluxe", ["category"] = -21, ["stack"] = 1 });
        var entries = state["menus"]!["shop_stock"]!["value"]!["entries"]!.AsArray();
        entries.Add(ShopEntry("(O)685"));
        var cash = scenario == "cash_short" ? 1504 : 1505;
        player["money"] = Field(cash);
        foreach (var entry in entries.OfType<JsonObject>())
        {
            entry["currency_balance"] = cash;
            entry["total_price_for_one_purchase"] = entry["price"]!.DeepClone();
            entry["trade_item"] = null;
            entry["is_recipe"] = false;
            entry["action_when_purchased_may_discard_or_mutate"] = false;
        }
        if (scenario == "ambiguous") entries.Add(entries[1]!.DeepClone());
        if (scenario == "trade") entries[1]!["trade_item"] = "(O)390";
        if (scenario == "cost_changed") entries[1]!["price"] = 6;
        snapshot.State = state.Deserialize<Dictionary<string, JsonElement>>()!;
        snapshot.StateHash = SnapshotHash.ComputeStateHash(snapshot.State);
        return snapshot;
    }

    private static SnapshotEnvelope Snapshot(
        string supplyQualifiedItemId,
        bool baitRequired,
        bool includeStock,
        bool waiting = false)
    {
        var inventory = baitRequired
            ? new JsonArray(new JsonObject
            {
                ["slot_index"] = 2,
                ["qualified_item_id"] = "(O)710",
                ["category"] = -9,
                ["stack"] = 1
            })
            : new JsonArray();
        var networkRows = baitRequired
            ? new JsonArray(new JsonObject
            {
                ["location_id"] = "Forest",
                ["tile_x"] = 10,
                ["tile_y"] = 10,
                ["exact_base_crab_pot"] = true,
                ["production_domain_complete"] = true,
                ["service_status"] = "bait_required",
                ["production_signature"] = "Forest|0.2|freshwater|715",
                ["possible_qualified_item_ids"] = new JsonArray("(O)715"),
                ["conservative_serviced_probability_status"] =
                    "complete_native_supported_bait_lower_bound",
                ["conservative_serviced_outcome_rows"] = new JsonArray(
                    new JsonObject
                    {
                        ["qualified_item_id"] = "(O)715",
                        ["single_cycle_probability"] = 0.05
                    })
            })
            : new JsonArray();
        var stockEntries = includeStock
            ? new JsonArray(ShopEntry(supplyQualifiedItemId))
            : new JsonArray();
        var placementCount = baitRequired ? 1 : 0;
        if (waiting)
        {
            stockEntries[0]!["executor_purchase_enabled"] = false;
            stockEntries[0]!["executor_block_reasons"] = new JsonArray("shop_menu_safety_timer_active");
        }
        var state = new JsonObject
        {
            ["time"] = new JsonObject
            {
                ["total_days"] = Field(10),
                ["time"] = Field(1000)
            },
            ["player"] = new JsonObject
            {
                ["location_id"] = Field("Beach"),
                ["tile_x"] = Field(10),
                ["tile_y"] = Field(10),
                ["energy"] = Field(270),
                ["money"] = Field(5000),
                ["inventory"] = Field(inventory),
                ["crab_pot_crafting"] = Field(new JsonObject
                {
                    ["projection_status"] =
                        "complete_learned_crab_pot_recipe_projection",
                    ["learned_crab_pot_recipe_count"] = 0,
                    ["recipe_learned"] = false,
                    ["rows"] = new JsonArray()
                }),
                ["crab_pot_placement"] = Field(new JsonObject
                {
                    ["projection_status"] =
                        "complete_inventory_crab_pots_across_loaded_persistent_locations",
                    ["inventory_crab_pot_count"] = placementCount,
                    ["rows"] = new JsonArray(),
                    ["potential_placement_locations"] = new JsonArray(
                        new JsonObject
                        {
                            ["location_id"] = "Beach",
                            ["placement_probe_status"] =
                                "native_legal_water_tiles_available",
                            ["static_legal_tile_ranges"] = new JsonArray(
                                new JsonObject
                                {
                                    ["y"] = 12,
                                    ["start_x"] = 15,
                                    ["end_x"] = 15,
                                    ["production_signature"] =
                                        "Beach|0.2|ocean|715",
                                    ["native_order_catch_rows"] =
                                        new JsonArray(new JsonObject
                                        {
                                            ["qualified_item_id"] = "(O)715"
                                        }),
                                    ["conservative_serviced_probability_status"] =
                                        "complete_native_supported_bait_lower_bound",
                                    ["conservative_serviced_outcome_rows"] =
                                        new JsonArray(new JsonObject
                                        {
                                            ["qualified_item_id"] = "(O)715",
                                            ["single_cycle_probability"] = 0.05
                                        })
                                })
                        })
                }),
                ["crab_pot_network"] = Field(new JsonObject
                {
                    ["projection_status"] =
                        "complete_crab_pots_across_loaded_persistent_locations",
                    ["placed_pot_count"] = networkRows.Count,
                    ["rows"] = networkRows
                })
            },
            ["menus"] = new JsonObject
            {
                ["active_menu"] = Field(new JsonObject
                {
                    ["is_open"] = true,
                    ["type"] = "ShopMenu"
                }),
                ["sleep_prompt_context"] = Field(new JsonObject { ["prompt_open"] = false }),
                ["menu_specific_state"] = Field(new JsonObject
                {
                    ["kind"] = "shop",
                    ["shop_id"] = "FishShop",
                    ["read_only"] = false,
                    ["held_item_present"] = false,
                    ["safety_timer"] = waiting ? 250 : 0
                }),
                ["shop_stock"] = Field(new JsonObject
                {
                    ["shop_id"] = "FishShop",
                    ["read_only"] = false,
                    ["safety_timer"] = waiting ? 250 : 0,
                    ["held_item_present"] = false,
                    ["currency"] = 0,
                    ["shop_on_purchase_present"] = false,
                    ["executor_purchase_enabled"] = !waiting,
                    ["entries"] = stockEntries
                })
            },
            ["current_location"] = new JsonObject
            {
                ["objects"] = Field(new JsonArray())
            },
            ["locations"] = new JsonObject
            {
                ["collision_grid"] = Field(new JsonObject
                {
                    ["location_id"] = "Beach",
                    ["width"] = 100,
                    ["height"] = 100,
                    ["notable_tiles"] = new JsonArray()
                })
            },
            ["world_progress"] = new JsonObject
            {
                ["fish_collection_progress"] = Field(new JsonObject
                {
                    ["eligible_species_count"] = 72,
                    ["caught_eligible_species_count"] = 71,
                    ["missing_species_count"] = 1,
                    ["missing_item_ids"] = new JsonArray("715"),
                    ["items"] = FishRows()
                })
            }
        };
        var values = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(
            state.ToJsonString())!;
        return new SnapshotEnvelope
        {
            SchemaVersion = "snapshot.v1",
            StateHash = SnapshotHash.ComputeStateHash(values),
            GameTick = 1,
            RealTimestamp = "2026-10-21T00:00:00Z",
            Completeness = "complete",
            State = values
        };
    }

    private static JsonObject ShopEntry(string qualifiedItemId)
    {
        var isCrabPot = qualifiedItemId == "(O)710";
        return new JsonObject
        {
            ["item_id"] = isCrabPot ? "710" : "685",
            ["qualified_item_id"] = qualifiedItemId,
            ["display_name"] = isCrabPot ? "Crab Pot" : "Bait",
            ["stack"] = 1,
            ["quality"] = 0,
            ["price"] = isCrabPot ? 1500 : 5,
            ["stock"] = int.MaxValue,
            ["infinite_stock"] = true,
            ["synced_key"] = qualifiedItemId,
            ["executor_purchase_enabled"] = true,
            ["executor_block_reasons"] = new JsonArray(),
            ["can_buy_item"] = true,
            ["can_afford_one_with_currency"] = true,
            ["can_afford_one_with_trade_item"] = true,
            ["could_inventory_accept"] = true,
            ["currency_balance"] = 5000
        };
    }

    private static JsonArray FishRows()
    {
        return new JsonArray(Enumerable.Range(0, 72)
            .Select(index => (JsonNode)new JsonObject
            {
                ["item_id"] = index == 0 ? "715" : "test_" + index,
                ["qualified_item_id"] = index == 0
                    ? "(O)715"
                    : "(O)test_" + index,
                ["caught"] = index != 0
            })
            .ToArray());
    }

    private static JsonObject Field(JsonNode value) => new()
    {
        ["value"] = value,
        ["status"] = "available"
    };

    private static JsonObject Field(string value) => Field(JsonValue.Create(value)!);

    private static JsonObject Field(int value) => Field(JsonValue.Create(value)!);

    private static void AssertParameter(
        IEnumerable<StardewAI.Contracts.Execution.SmallModelActionParameter> parameters,
        string name,
        string value)
    {
        Assert.Contains(parameters, parameter =>
            parameter.Name == name && parameter.Value == value);
    }
}
