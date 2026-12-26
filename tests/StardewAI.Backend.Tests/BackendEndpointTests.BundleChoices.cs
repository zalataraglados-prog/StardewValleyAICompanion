using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Training;

namespace StardewAI.Backend.Tests;

public sealed partial class BackendEndpointTests
{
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
