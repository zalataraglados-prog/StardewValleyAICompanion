using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Core.Tests;

public sealed class CrabPotSupplyMainlineTests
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

    [Theory]
    [InlineData("(O)685", true)]
    [InlineData("(O)710", false)]
    public void DeferredSupplyKeepsPurposeAndExactShopIdentity(string product, bool bait)
    {
        var snapshot = Snapshot(product, bait, true, waiting: true);
        var availability = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, new[] { "fishing.collect_crab_pots" });
        var candidate = Assert.Single(new EventCandidateRanker().Rank(
            new BaselineTrainingReport(), availability, "goal.fishing.complete_master_angler"));
        var plan = new DailyPlanCompiler().Compile(new[] { candidate }, snapshot.StateHash);
        var queue = new ActionQueueCompiler().Compile(plan, snapshot);
        Assert.Equal(new[] { "executor.wait_ticks", "executor.buy_shop_item", "executor.close_menu" },
            queue.Items.Select(item => item.OptionId));
        Assert.All(queue.Items, item => Assert.Empty(item.BlockingReasons));
        AssertParameter(queue.Items[1].NormalizedCommand.Parameters,
            "compiler_context.runtime_shop_stock_recheck_required", "true");

        var wait = JsonSerializer.SerializeToNode(queue.Items[0])!.AsObject();
        var lease = QueueReplanFilter.ReadObjectiveContinuation(wait);
        Assert.NotNull(lease);
        Assert.Equal("economy_purchase", lease["kind"]!.ToString());
        Assert.Equal("fishing.collect_crab_pots", lease["option_id"]!.ToString());
        Assert.Null(QueueReplanFilter.ReadContinuationToStartAfterAppliedStep(
            JsonSerializer.SerializeToNode(queue.Items[2])!.AsObject()));
        Assert.True(MasterAnglerCurrentCandidateMatcher.TryReadCompletePossibleFish(
            candidate, out var outcomes));
        Assert.Equal("(O)715", Assert.Single(outcomes));

        plan.Steps[1].Parameters.Single(p => p.Name == "continuation.crab_pot_supply_kind").Value = "wrong";
        Assert.Equal("blocked", new ActionQueueCompiler().Compile(plan, snapshot).Status);
    }

    [Fact]
    public void AlternateStandsShareOneObjectiveAndOnlyTheSameOfferCanResume()
    {
        var snapshot = Snapshot("(O)685", true, true);
        var availability = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, new[] { "fishing.collect_crab_pots" });
        var offer = Assert.Single(new EventCandidateRanker().Rank(
            new BaselineTrainingReport(), availability, "goal.fishing.complete_master_angler"));
        var buy = JsonSerializer.SerializeToNode(offer)!.AsObject();
        var stands = new JsonArray();
        foreach (var x in new[] { 5, 4, 6 })
        {
            var stand = buy.DeepClone().AsObject();
            stand["candidate_id"] = "approach:" + x;
            stand["kind"] = "interact_endpoint";
            stand["tile_x"] = x;
            stand["tile_y"] = 5;
            stands.Add(stand);
        }
        var optional = buy.DeepClone().AsObject();
        optional["candidate_id"] = "unrelated";
        optional["rank"] = 50;
        optional["option_id"] = "economy.buy_supplies";
        optional["shop_id"] = "Blacksmith";
        var full = stands.DeepClone().AsArray();
        full.Add(optional);
        var plan = new DailyPlanCompiler().Compile(
            full.Deserialize<PolicyEventCandidatePrediction[]>()!, snapshot.StateHash);
        Assert.Single(plan.CandidateAudit.Where(row => row.Decision == "accepted"));
        Assert.Contains(plan.CandidateAudit, row => row.CandidateId == "unrelated" &&
            row.Decision == "skipped" && row.Reasons.Contains("rolling_horizon_fresh_replan_barrier"));
        var decision = SelectedQueueDecisionLease.CreateFromPlan(plan,
            new JsonObject { ["ranked_event_candidates"] = stands });
        var selected = Assert.Single(decision.Candidates);
        var continuation = Assert.IsType<JsonObject>(selected.ObjectiveContinuation);
        var menu = new JsonArray(buy);
        Assert.Single(SelectedQueueCandidateMatcher.FilterMaterializedCandidates(menu, selected));
        buy["parameters"]!.AsArray().Single(p => p!["name"]!.ToString() == "continuation.stock_id")!["value"] = "changed";
        Assert.Empty(SelectedQueueCandidateMatcher.FilterMaterializedCandidates(menu, selected));

        var released = new List<JsonObject>();
        var refresh = new JsonObject { ["state_hash"] = "stale", ["objective"] = continuation.DeepClone() };
        var state = JsonSerializer.SerializeToNode(snapshot)!.AsObject();
        Assert.False(QueueReplanFilter.ReleaseUnavailableSupply(refresh, state, released));
        refresh["state_hash"] = snapshot.StateHash;
        Assert.True(QueueReplanFilter.ReleaseUnavailableSupply(refresh, state, released));
        Assert.Empty(QueueReplanFilter.FilterSuppressedContinuations(stands, released));
        Assert.Single(QueueReplanFilter.FilterSuppressedContinuations(menu, released));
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

    [Fact]
    public void OneSelectionHasTwoReceiptsAndCannotPayAgainToResumeClose()
    {
        var snapshot = VisitSnapshot("ready");
        var options = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, ["fishing.collect_crab_pots"]);
        var ranked = new EventCandidateRanker().Rank(new BaselineTrainingReport(), options,
            "goal.fishing.complete_master_angler");
        var plan = new DailyPlanCompiler().Compile(ranked, snapshot.StateHash);
        var queue = JsonSerializer.SerializeToNode(new ActionQueueCompiler().Compile(plan, snapshot))!.AsObject();
        var ranking = new JsonObject { ["ranked_event_candidates"] = JsonSerializer.SerializeToNode(ranked) };
        var items = queue["items"]!.AsArray().Select(node => node!.AsObject()).ToArray();
        var root = items[0];
        var extra = items[1];
        var close = items[2];
        foreach (var lease in new[] { SelectedQueueDecisionLease.Create(queue, ranking),
                     SelectedQueueDecisionLease.CreateFromPlan(plan, ranking) })
            Assert.Equal("(O)710", Assert.Single(lease.Candidates).ObjectiveContinuation!["qualified_item_id"]!.GetValue<string>());
        Assert.True(QueueReplanFilter.WouldSplitShopTransaction(root, extra, 2));
        Assert.False(QueueReplanFilter.WouldSplitShopTransaction(root, extra, 3));
        Assert.True(QueueReplanFilter.WouldSplitShopTransaction(extra, close, 1));
        Assert.Null(QueueReplanFilter.ReadContinuationToStartAfterAppliedStep(close));
        foreach (var item in new[] { root, extra })
            Assert.True(QueueReplanFilter.CompletesObjectiveContinuation(item,
                QueueReplanFilter.ReadContinuationToStartAfterAppliedStep(item), "applied", null, true));

        var receipt = JsonNode.Parse("""
            {"option_id":"executor.buy_shop_item","status":"applied","primitive_verification_status":"verified",
             "changed_facts":[{"path":"player.money","before":1505,"after":5},
                              {"path":"player.inventory.(O)710.count","before":0,"after":1}]}
            """)!.AsObject();
        var after = JsonSerializer.SerializeToNode(snapshot)!.AsObject();
        var player = after["state"]!["player"]!;
        player["crab_pot_placement"]!["value"]!["inventory_crab_pot_count"] = 1;
        player["inventory"]!["value"]!.AsArray().Add(new JsonObject { ["qualified_item_id"] = "(O)710", ["stack"] = 1 });
        player["money"]!["value"] = 5;
        var bait = after["state"]!["menus"]!["shop_stock"]!["value"]!["entries"]![1]!;
        bait["currency_balance"] = 5;
        Assert.True(QueueReplanFilter.CanContinueFirstUse(root, extra, receipt, after));
        receipt["primitive_verification_status"] = "unverified";
        Assert.False(QueueReplanFilter.CanContinueFirstUse(root, extra, receipt, after));
        receipt["primitive_verification_status"] = "verified";
        bait["price"] = 6;
        Assert.False(QueueReplanFilter.CanContinueFirstUse(root, extra, receipt, after));
        bait["price"] = 5;
        player["inventory"]!["value"]!.AsArray().Add(new JsonObject { ["category"] = -21, ["stack"] = 1 });
        Assert.False(QueueReplanFilter.CanContinueFirstUse(root, extra, receipt, after));
        ranking["ranked_event_candidates"]![0]!["parameters"] = new JsonArray();
        Assert.Throws<InvalidOperationException>(() => SelectedQueueDecisionLease.Create(queue, ranking));
    }

    [Theory]
    [InlineData("required", true)]
    [InlineData("alternatives", false)]
    [InlineData("balance_changed", false)]
    [InlineData("bag_full", false)]
    [InlineData("other_counter", false)]
    [InlineData("stock_gone", false)]
    public void AdjacentIndependentOrdersShareACounterOnlyWhileTheSecondOrderIsStillValid(
        string scenario, bool keepOpen)
    {
        var snapshot = VisitSnapshot("ready");
        var options = new CandidateOptionAvailabilityEvaluator().Evaluate(snapshot, ["economy.buy_supplies"]);
        var orders = new EventCandidateRanker().Rank(new BaselineTrainingReport(), options, "daily.closed_loop")
            .OrderByDescending(row => row.UnitPrice).ToArray();
        Assert.Equal(2, orders.Length);
        orders[0].Rank = 1;
        orders[1].Rank = 2;
        var ids = orders.Select(row => row.CandidateId).ToArray();
        var plan = new DailyPlanCompiler().CompileWithPrimaryGoal(orders, snapshot.StateHash, 1000,
            scenario == "alternatives" ? [] : [ids[0]], scenario == "alternatives" ? ids : [ids[1]]);
        var queue = new ActionQueueCompiler().Compile(plan, snapshot);
        var items = queue.Items.Select(row => JsonSerializer.SerializeToNode(row)!.AsObject()).ToArray();
        Assert.Equal(4, items.Length);
        var receipt = JsonNode.Parse("""
            {"option_id":"executor.buy_shop_item","status":"applied","primitive_verification_status":"verified",
             "changed_facts":[{"path":"player.money","before":1505,"after":5},
                              {"path":"player.inventory.(O)710.count","before":0,"after":1}]}
            """)!.AsObject();
        var after = JsonSerializer.SerializeToNode(snapshot)!.AsObject();
        var shop = after["state"]!["menus"]!["shop_stock"]!["value"]!;
        if (scenario == "other_counter") shop["shop_id"] = "different";
        var second = shop["entries"]![1]!;
        second["currency_balance"] = scenario == "balance_changed" ? 4 : 5;
        if (scenario == "bag_full") second["could_inventory_accept"] = false;
        if (scenario == "stock_gone") shop["entries"]!.AsArray().RemoveAt(1);
        Assert.Equal(keepOpen, QueueReplanFilter.CanShareCounter(items[0], items[1], items[2], items[3], receipt, after));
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
