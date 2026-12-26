using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Strategy;
using StardewAI.Core.Training;

namespace StardewAI.Backend.Tests;

public sealed partial class BackendEndpointTests
{
    private static SnapshotEnvelope SharedChoiceFrame(int ordinary, int silver, bool swap, bool local = false)
    {
        var frame = ChoiceFrame(4, 1, ordinary);
        var player = JsonSerializer.SerializeToNode(frame.State["player"])!;
        var farm = JsonSerializer.SerializeToNode(frame.State["farm"])!;
        var bag = player["inventory"]!["value"]!.AsArray();
        var slots = farm["material_inventory_graph"]!["value"]!["inventory_nodes"]![0]!["slots"]!.AsArray();
        var world = JsonSerializer.SerializeToNode(frame.State["world_progress"])!;
        var center = world["community_center"]!["value"]!;
        center["community_center_is_current_location"] = local;
        center["projected_bundle_row_count"] = 2;
        center["bundle_data_row_count"] = 2;
        if (local) player["location_id"]!["value"] = "CommunityCenter";
        foreach (var list in new[] { bag, slots })
        {
            list.Add(list[0]!.DeepClone());
            list[1]!["stack"] = silver;
            list[1]!["quality"] = 1;
            if (swap)
            {
                var first = list[0]!;
                list.RemoveAt(0);
                list.Add(first);
            }
            list[0]!["slot_index"] = 2;
            list[1]!["slot_index"] = 3;
        }
        var rows = center["bundle_rows"]!.AsArray();
        var template = rows[0]!;
        rows.Clear();
        foreach (var (id, count, done) in new[] { (12, 10, 2), (13, 50, 1) })
        {
            var row = template.DeepClone();
            row["bundle_id"] = id;
            row["bundle_data_key"] = "Pantry/" + id;
            row["area_name"] = "Pantry";
            row["area_completion_mail_id"] = "ccPantry";
            row["required_slot_count"] = done + 1;
            row["completed_ingredient_count"] = done;
            row["ingredients"] = JsonSerializer.SerializeToNode(Enumerable.Range(0, done + 2).Select(i => new
            {
                ingredient_index = i, item_id_or_category = i == done ? "24" : (100 + i).ToString(),
                completed = i < done, required_stack = i == done ? count : 1, minimum_quality = 0
            }));
            var offers = row["donation_candidates"]!.AsArray();
            offers.Clear();
            foreach (var source in bag)
            {
                var stack = (int)source!["stack"]!;
                if (stack < count) continue;
                var offer = template["donation_candidates"]![0]!.DeepClone();
                offer["inventory_slot_index"] = (int)source["slot_index"]!;
                offer["quality"] = (int)source["quality"]!;
                offer["ingredient_index"] = done;
                offer["required_stack"] = count;
                offer["stack_before"] = stack;
                offer["stack_after"] = stack - count;
                offer["inventory_item_total_before"] = ordinary + silver;
                offer["inventory_item_total_after"] = ordinary + silver - count;
                offer["completed_ingredient_count_before"] = done;
                offer["completed_ingredient_count_after"] = done + 2;
                offer["newly_appearing_note_area_ids"] = new JsonArray();
                if (local) offer["action_status"] = "ready";
                offers.Add(offer);
            }
            rows.Add(row);
        }
        frame.State["player"] = JsonSerializer.SerializeToElement(player);
        frame.State["farm"] = JsonSerializer.SerializeToElement(farm);
        frame.State["world_progress"] = JsonSerializer.SerializeToElement(world);
        frame.StateHash = SnapshotHash.ComputeStateHash(frame.State);
        return frame;
    }

    [Theory]
    [InlineData(50, 10, false, 0)]
    [InlineData(50, 10, true, 0)]
    [InlineData(51, 10, true, 1)]
    [InlineData(51, 10, false, 1)]
    [InlineData(50, 11, false, 1)]
    [InlineData(51, 11, false, 2)]
    [InlineData(50, 9, false, 2)]
    public void SharedChoiceShipmentsKeepTwoWholeDonations(int ordinary, int silver, bool swap, int allowed)
    {
        var s = SharedChoiceFrame(ordinary, silver, swap);
        var ledger = new InMemoryStrategyCommitmentRepository().Get(s);
        var evaluator = new CandidateOptionAvailabilityEvaluator();
        var ranked = new EventCandidateRanker().Rank(new(), evaluator.EvaluateForAutonomousRuntimePlanning(
            s, [], ledger, protectProductionStock: true)).Where(c => c.Kind == "ship_inventory_item_to_bin").ToArray();
        Assert.Equal(allowed, ranked.Length);
        if (allowed == 0) return;
        if (allowed == 1) Assert.Equal((ordinary > 50) != swap ? 2 : 3, ranked[0].SlotIndex);
        var plan = new DailyPlanCompiler().CompileJointRequest(new()
        {
            StateHash = s.StateHash, GoalId = "grandpa.maximum_21", UseJointCalendar = true,
            RankedEventCandidates = ranked
        }, s, 900, 300, 100, ledger);
        var queue = new ActionQueueCompiler().Compile(plan, s, ledger);
        Assert.Equal("pending", queue.Status);
        var shipments = queue.Items.Where(i => i.OptionId == "executor.ship_inventory_item_to_bin").ToArray();
        Assert.Equal(allowed, shipments.Length);
        if (allowed != 1) return;
        var exact = SharedChoiceFrame(50, 10, swap);
        var dispatch = new ActionQueueDispatchReadinessService();
        Assert.True(dispatch.Evaluate(queue, shipments[0], ledger, s.StateHash, s).Ready);
        Assert.False(dispatch.Evaluate(queue, shipments[0], ledger, exact.StateHash, exact,
            new StrategyCommitmentRead(exact, _ => ledger)).Ready);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SharedChoiceReassignsTheLargeColumnButCannotSpendBothAlternatives(bool swap)
    {
        var s = SharedChoiceFrame(50, 50, swap);
        var ledger = new InMemoryStrategyCommitmentRepository().Get(s);
        var available = new CandidateOptionAvailabilityEvaluator().EvaluateForAutonomousRuntimePlanning(
            s, [], ledger, protectProductionStock: true);
        var ranked = new EventCandidateRanker().Rank(new(), available)
            .Where(c => c.Kind == "ship_inventory_item_to_bin").ToArray();
        Assert.Equal(2, ranked.Length);
        if (swap) Array.Reverse(ranked);
        var calendar = new DailyPlanCompiler();
        var plan = calendar.CompileJointRequest(new()
        {
            StateHash = s.StateHash, GoalId = "grandpa.maximum_21", UseJointCalendar = true,
            RankedEventCandidates = ranked
        }, s, 900, 300, 100, ledger);
        var compiler = new ActionQueueCompiler();
        var joint = compiler.Compile(plan, s, ledger);
        Assert.Equal("pending", joint.Status);
        var shipment = Assert.Single(joint.Items, i => i.OptionId == "executor.ship_inventory_item_to_bin");
        var detached = compiler.Compile(calendar.Compile(ranked, s.StateHash), s, ledger);
        Assert.Contains("teacher_bundle_material_required", detached.CompilerDiagnostics);
        var source = shipment.NormalizedCommand.Parameters.Single(p => p.Name == "slot_index").Value;
        var shippingOrdinary = (source == "2") != swap;
        var changed = SharedChoiceFrame(shippingOrdinary ? 50 : 49, shippingOrdinary ? 49 : 50, swap);
        var ready = new ActionQueueDispatchReadinessService().Evaluate(joint, shipment, ledger, changed.StateHash,
            changed, new StrategyCommitmentRead(changed, _ => ledger));
        Assert.False(ready.Ready);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SharedChoiceDonationLeavesTheOtherBundleAchievable(bool swap)
    {
        var s = SharedChoiceFrame(50, 10, swap, local: true);
        var ledger = new InMemoryStrategyCommitmentRepository().Get(s);
        var evaluator = new CandidateOptionAvailabilityEvaluator();
        const string option = "community_center.donate_bundle_items";
        var manual = evaluator.Evaluate(s, [option], commitmentLedger: ledger);
        Assert.Equal(3, manual.Options.Single().EventCandidates.Count(c => c.Available));
        var available = evaluator.EvaluateForAutonomousRuntimePlanning(s, [], ledger, protectProductionStock: true);
        var donations = new EventCandidateRanker().Rank(new(), available)
            .Where(c => c.Kind == "donate_community_center_item").ToArray();
        Assert.Equal(2, donations.Length);
        foreach (var row in donations)
        {
            Assert.Equal((row.Quantity == 50) != swap ? 2 : 3, row.SlotIndex);
            var plan = new DailyPlanCompiler().Compile([row], s.StateHash);
            var queue = new ActionQueueCompiler().Compile(plan, s, ledger);
            var item = Assert.Single(queue.Items);
            Assert.True(item.Status == "pending", string.Join(";", item.BlockingReasons));
            Assert.True(new ActionQueueDispatchReadinessService().Evaluate(queue, item, ledger, s.StateHash, s).Ready);
            ledger.Revision++;
            Assert.False(new ActionQueueDispatchReadinessService().Evaluate(queue, item, ledger, s.StateHash, s).Ready);
            Assert.Equal("blocked", new ActionQueueCompiler().Compile(plan, s, ledger).Status);
            ledger.Revision--;
        }
        var both = new DailyPlanCompiler().Compile(donations, s.StateHash);
        Assert.Single(both.Steps, step => step.Kind == "donate_community_center_item");
    }

    private static SnapshotEnvelope ChoiceFrame(int done, int held, int stack = 1, bool shop = false)
    {
        var frame = BundleStockFrame(stack, shop: shop);
        if (shop)
        {
            var menu = JsonSerializer.SerializeToNode(frame.State["menus"])!;
            menu["sleep_prompt_context"] = JsonSerializer.SerializeToNode(new
                { status = "available", value = new { prompt_open = false } });
            frame.State["menus"] = JsonSerializer.SerializeToElement(menu);
        }
        var player = JsonSerializer.SerializeToNode(frame.State["player"])!;
        var bag = player["inventory"]!["value"]!.AsArray();
        var farm = JsonSerializer.SerializeToNode(frame.State["farm"])!;
        var slots = farm["material_inventory_graph"]!["value"]!["inventory_nodes"]![0]!["slots"]!.AsArray();
        var world = JsonSerializer.SerializeToNode(frame.State["world_progress"])!;
        var center = world["community_center"]!["value"]!;
        center["can_read_junimo_text"] = true;
        center["location_accessible"] = true;
        center["location_accessible"] = false;
        center["lifecycle"] = new JsonObject { ["door_unlock_received"] = true };
        center["complete_bundle_count"] = 0;
        center["bundle_data_row_count"] = 1;
        center["projected_bundle_row_count"] = 1;
        center["unavailable_bundle_row_count"] = 0;
        var row = center["bundle_rows"]![0]!;
        row["note_appears"] = true;
        row["note_tile_x"] = 10;
        row["note_tile_y"] = 10;
        row["interaction_tile_x"] = 10;
        row["interaction_tile_y"] = 10;
        row["area_mutex_locked"] = false;
        row["required_slot_count"] = 5;
        row["completed_ingredient_count"] = done;
        var donations = new JsonArray();
        row["donation_candidates"] = donations;
        var prototype = JsonSerializer.SerializeToNode(new { required_stack = 1, quality = 0,
            runtime_type = "StardewValley.Object", completes_area = false, expected_area_complete_after = false,
            expected_area_completion_mail_pending_after = false, expected_bulletin_thank_you_pending_after = false })!;
        var ingredients = row["ingredients"]!.AsArray();
        ingredients.Clear();
        string[] ids = ["16", "18", "20", "22", "24", "188", "190", "192", "250", "254"];
        for (int i = 0; i < ids.Length; i++)
        {
            var id = ids[(i + 4 - done) % ids.Length];
            ingredients.Add(new JsonObject { ["ingredient_index"] = i, ["item_id_or_category"] = id,
                ["completed"] = i < done, ["required_stack"] = 1, ["minimum_quality"] = 0 });
            if (i < done || i >= done + held) continue;
            if (i != done)
            {
                bag.Add(bag[0]!.DeepClone());
                slots.Add(slots[0]!.DeepClone());
            }
            var index = i - done;
            var slot = 2 + index;
            foreach (var item in new[] { bag[index]!, slots[index]! })
            {
                item["slot_index"] = slot;
                item["qualified_item_id"] = "(O)" + id;
                item["item_id"] = id;
            }
            var offer = prototype.DeepClone();
            offer["inventory_slot_index"] = slot;
            offer["item_id"] = id;
            offer["qualified_item_id"] = "(O)" + id;
            offer["ingredient_index"] = i;
            offer["inventory_item_total_before"] = stack;
            offer["stack_before"] = stack;
            offer["inventory_item_total_after"] = stack - 1;
            offer["stack_after"] = stack - 1;
            offer["completed_ingredient_count_before"] = done;
            offer["completed_ingredient_count_after"] = done == 4 ? ids.Length : done + 1;
            offer["completes_bundle"] = done == 4;
            offer["expected_bundle_reward_available_after"] = done == 4;
            offer["expected_complete_bundle_count_after"] = done == 4 ? 1 : 0;
            offer["action_status"] = "community_center_not_current_location";
            donations.Add(offer);
        }
        frame.State["player"] = JsonSerializer.SerializeToElement(player);
        frame.State["farm"] = JsonSerializer.SerializeToElement(farm);
        frame.State["world_progress"] = JsonSerializer.SerializeToElement(world);
        frame.StateHash = SnapshotHash.ComputeStateHash(frame.State);
        return frame;
    }

    [Theory]
    [InlineData(4, 1, 1, false, 0)]
    [InlineData(4, 1, 1, true, 0)]
    [InlineData(0, 5, 1, false, 0)]
    [InlineData(4, 2, 1, false, 1)]
    [InlineData(4, 2, 1, true, 1)]
    [InlineData(4, 2, 2, false, 2)]
    [InlineData(0, 6, 1, false, 1)]
    [InlineData(4, 1, 2, false, 1)]
    [InlineData(4, 1, 2, true, 0)]
    [InlineData(0, 1, 1, false, 1)]
    [InlineData(3, 1, 1, false, 1)]
    public async Task CompletedChoiceSetSurvivesTheWholeTradePlan(int done, int held, int stack, bool shop, int expected)
    {
        using var app = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<IStrategyCommitmentRepository>();
            services.AddSingleton<IStrategyCommitmentRepository>(new InMemoryStrategyCommitmentRepository());
        }));
        using var client = app.CreateClient();
        var source = ChoiceFrame(done, held, stack, shop);
        app.Services.GetRequiredService<StateStore>().Snapshots[source.StateHash] = source;
        var kind = shop ? "sell_shop_item" : "ship_inventory_item_to_bin";
        async Task<PolicyEventCandidatePrediction[]> Rank(bool automatic)
        {
            using var response = await client.PostAsJsonAsync("/api/v1/planner/baseline/rank-options",
                new BaselinePredictionRequest { TrainingReport = new(), StateHash = source.StateHash,
                    GoalId = "grandpa.maximum_21", PrepareGrandpaPrerequisites = automatic });
            response.EnsureSuccessStatusCode();
            var result = (await response.Content.ReadFromJsonAsync<AvailabilityAwarePolicyPredictionEnvelope>())!;
            return result.RankedEventCandidates.Where(r => r.Kind == kind).ToArray();
        }
        Assert.Equal(held, (await Rank(false)).Length);
        var rows = await Rank(true);
        if (expected == 0)
        {
            Assert.Empty(rows);
            return;
        }
        Assert.Equal(held, rows.Length);
        using var compiled = await client.PostAsJsonAsync("/api/v1/planner/daily-plan/compile",
            new DailyPlanCompileRequest { StateHash = source.StateHash, GoalId = "grandpa.maximum_21",
                MaxCandidates = 10, UseJointCalendar = true, CompileActionQueue = true, RankedEventCandidates = rows });
        compiled.EnsureSuccessStatusCode();
        var queue = (await compiled.Content.ReadFromJsonAsync<JsonObject>())!["action_queue"]!;
        Assert.True((string?)queue["status"] == "pending", string.Join(";", queue["items"]!.AsArray()
            .Select(item => item!["option_id"] + ":" + item["blocking_reasons"]?.ToJsonString())));
        var commands = queue["items"]!.AsArray().OfType<JsonObject>()
            .Where(i => (string?)i["option_id"] == "executor." + kind).ToArray();
        Assert.Equal(expected, commands.Length);
        if (held != 2 || stack != 1) return;
        if (!shop)
        {
            // Detached candidates have no joint calendar to truncate the suffix.
            using var detached = await client.PostAsJsonAsync("/api/v1/planner/daily-plan/compile",
                new DailyPlanCompileRequest { StateHash = source.StateHash, GoalId = "grandpa.maximum_21",
                    CompileActionQueue = true, RankedEventCandidates = rows });
            detached.EnsureSuccessStatusCode();
            var batch = (await detached.Content.ReadFromJsonAsync<JsonObject>())!["action_queue"]!;
            Assert.Equal("blocked", (string?)batch["status"]);
            Assert.Contains("teacher_bundle_material_required", batch["compiler_diagnostics"]!.ToJsonString());
        }

        // The original source is unchanged. Only its substitute becomes unavailable.
        var current = ChoiceFrame(done, held, stack, shop);
        var item = Assert.Single(commands);
        var parameters = item["normalized_command"]!["parameters"]!.AsArray();
        var slot = int.Parse((string)parameters.Single(p => (string?)p!["name"] == "slot_index")!["value"]!);
        var world = JsonSerializer.SerializeToNode(current.State["world_progress"])!;
        var offers = world["community_center"]!["value"]!["bundle_rows"]![0]!["donation_candidates"]!.AsArray();
        offers.RemoveAt(slot == 2 ? 1 : 0);
        current.State["world_progress"] = JsonSerializer.SerializeToElement(world);
        foreach (var section in new[] { "player", "farm" })
        {
            var state = JsonSerializer.SerializeToNode(current.State[section])!;
            var inventory = section == "player" ? state["inventory"]!["value"]! :
                state["material_inventory_graph"]!["value"]!["inventory_nodes"]![0]!["slots"]!;
            inventory.AsArray().RemoveAt(slot == 2 ? 1 : 0);
            current.State[section] = JsonSerializer.SerializeToElement(state);
        }
        current.StateHash = SnapshotHash.ComputeStateHash(current.State);
        app.Services.GetRequiredService<StateStore>().Snapshots[current.StateHash] = current;
        var method = typeof(LiveTrainingOptions).Assembly.GetType("Program", true)!
            .GetMethod("ReadDispatchReadinessAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        async Task<bool> Ready(SnapshotEnvelope snapshot)
        {
            var result = await (Task<JsonObject?>)method.Invoke(null, new object[] {
                client, new LiveTrainingOptions { BackendUrl = client.BaseAddress!.ToString().TrimEnd('/') },
                item, snapshot.StateHash, queue["queue_id"]!.GetValue<string>() })!;
            return result!["ready"]!.GetValue<bool>();
        }
        Assert.True(await Ready(source));
        Assert.False(await Ready(current));
    }
}
