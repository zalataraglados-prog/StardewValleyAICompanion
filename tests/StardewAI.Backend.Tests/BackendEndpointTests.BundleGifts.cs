using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using StardewAI.Contracts.State;
using StardewAI.Core.Training;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed partial class BackendEndpointTests
{
    private static SnapshotEnvelope ArrivalWithGift(int count)
    {
        var frame = BundleStockFrame(count);
        static JsonNode Field(object value) => JsonSerializer.SerializeToNode(new { status = "available", value })!;
        var player = JsonSerializer.SerializeToNode(frame.State["player"])!;
        player["spouse"] = Field("");
        player["active_dialogue_events"] = Field(Array.Empty<string>());
        var item = player["inventory"]!["value"]![0]!;
        item["is_object"] = true;
        item["can_be_given_as_gift"] = true;
        item["object_quest_item"] = false;
        item["object_big_craftable"] = false;
        item["is_furniture"] = false;
        item["is_wallpaper"] = false;
        item["protected_from_auto_sell"] = false;
        item["base_tag_not_giftable"] = false;
        item["context_tags"] = new JsonArray();
        frame.State["player"] = JsonSerializer.SerializeToElement(player);
        var locations = JsonSerializer.SerializeToNode(frame.State["locations"])!;
        locations["route_action_branch_coverage"] = Field(new { rows = Array.Empty<object>() });
        frame.State["locations"] = JsonSerializer.SerializeToElement(locations);
        frame.State["time"] = JsonSerializer.SerializeToElement(new { time = Field(900), year = Field(1), is_green_rain = Field(false) });
        frame.State["menus"] = JsonSerializer.SerializeToElement(new { active_menu = Field(new { is_open = false, type = "none" }) });
        frame.State["npcs"] = JsonSerializer.SerializeToElement(new
        {
            social_interaction = Field(new[] { new { name = "Abigail", display_name = "Abigail", master_data_present = true,
                gift_taste_master_data_present = true, current_instance_loaded = true, location_id = "Farm", tile_x = 6, tile_y = 6,
                facing_direction = 2, is_villager = true, simple_non_villager_npc = false, is_invisible = false, is_sleeping = false,
                has_controller = false, is_busy = false, schedule_loaded = true, can_socialize = true, can_socialize_complete = true,
                can_receive_gifts = true, can_receive_gifts_complete = true, is_birthday = false, current_route_window_complete = true } }),
            friendships = Field(new[] { new { npc_name = "Abigail", points = 250, heart_level = 1,
                gifts_this_week = 0, gifts_today = 0, talked_to_today = false, is_divorced = false } }),
            schedules = Field(Array.Empty<object>()),
            gift_tastes = Field(new[] { new { npc_name = "Abigail", slot_index = 2, qualified_item_id = "(O)24", quality = 0,
                taste = "like", expected_friendship_delta = "45", expected_friendship_delta_complete = true, complete = true } })
        });
        frame.StateHash = SnapshotHash.ComputeStateHash(frame.State);
        return frame;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BundleGiftLockedArrivalAndActualDispatchRecheckFreshStock(bool choice)
    {
        using var app = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<IStrategyCommitmentRepository>();
            services.AddSingleton<IStrategyCommitmentRepository>(new InMemoryStrategyCommitmentRepository());
        }));
        using var client = app.CreateClient();
        var single = ArrivalWithGift(1);
        var spare = ArrivalWithGift(2);
        if (choice)
        {
            single.State["world_progress"] = ChoiceFrame(4, 1).State["world_progress"];
            spare.State["world_progress"] = ChoiceFrame(4, 1, 2).State["world_progress"];
            single.StateHash = SnapshotHash.ComputeStateHash(single.State);
            spare.StateHash = SnapshotHash.ComputeStateHash(spare.State);
        }
        foreach (var frame in new[] { single, spare })
            app.Services.GetRequiredService<StateStore>().Snapshots[frame.StateHash] = frame;
        var program = typeof(LiveTrainingOptions).Assembly.GetType("Program", true)!;
        var options = new LiveTrainingOptions { BackendUrl = client.BaseAddress!.ToString().TrimEnd('/'),
            ContinueGlobalDailyPlanAfterCropTeacherRun = true, UseJointDailyCalendar = true };
        var continuation = new JsonObject { ["kind"] = "social", ["option_id"] = "social.gift_npc",
            ["npc_name"] = "Abigail", ["target_location"] = "Farm", ["slot_index"] = "2", ["qualified_item_id"] = "(O)24" };
        var selected = new SelectedQueueCandidateLock(0, "prior-route", "social.gift_npc", new(), continuation);
        var refresh = program.GetMethod("BuildQueueFromSelectedCandidateAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        async Task<(JsonObject, JsonObject, JsonObject, JsonObject)> Refresh(SnapshotEnvelope frame) =>
            await (Task<(JsonObject, JsonObject, JsonObject, JsonObject)>)refresh.Invoke(null,
                new object?[] { client, options, frame.StateHash, "grandpa.maximum_21", selected, null, null })!;
        var (_, _, queue, evidence) = await Refresh(spare);
        Assert.Equal(1, evidence["selected_candidate_count"]!.GetValue<int>());
        var gift = Assert.Single(queue["items"]!.AsArray().OfType<JsonObject>()
            .Where(i => i["option_id"]!.ToString() == "executor.social_interact"));
        Assert.Equal("pending", gift["status"]!.ToString());
        var dispatch = program.GetMethod("ReadDispatchReadinessAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        async Task<bool> Ready(SnapshotEnvelope frame)
        {
            var result = await (Task<JsonObject?>)dispatch.Invoke(null, new object[] {
                client, options, gift, frame.StateHash, queue["queue_id"]!.GetValue<string>() })!;
            return result!["ready"]!.GetValue<bool>();
        }
        Assert.True(await Ready(spare));
        Assert.False(await Ready(single));
        var (_, _, _, held) = await Refresh(single);
        Assert.Equal(0, held["selected_candidate_count"]!.GetValue<int>());
        Assert.Contains("teacher_bundle_material_required", held.ToJsonString());
    }
}
