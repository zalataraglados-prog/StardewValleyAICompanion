using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using StardewAI.Contracts.State;
using StardewAI.Core.Training;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed partial class BackendEndpointTests
{
    private static JsonObject SocialObjective(bool gift) => new()
    {
        ["kind"] = "social", ["option_id"] = gift ? "social.gift_npc" : "social.talk_npc",
        ["npc_name"] = "Abigail", ["target_location"] = "Farm", ["slot_index"] = gift ? "2" : "",
        ["qualified_item_id"] = gift ? "(O)24" : "", ["partnership_action_kind"] = "",
        ["retry_count"] = "", ["retry_game_time"] = ""
    };

    [Theory]
    [InlineData("talk", "executor.social_interact")]
    [InlineData("walk", "executor.social_interact")]
    [InlineData("gift", "executor.social_interact")]
    [InlineData("retry", "executor.wait_ticks")]
    [InlineData("giftRetry", "executor.wait_ticks")]
    [InlineData("giftRetryReserved", null)]
    [InlineData("late", null)]
    [InlineData("lateRetry", null)]
    [InlineData("exhausted", null)]
    [InlineData("stalled", null)]
    [InlineData("wrongSlot", null)]
    [InlineData("wrongItem", null)]
    [InlineData("missingGiftIdentity", null)]
    [InlineData("absent", null)]
    [InlineData("held", null)]
    [InlineData("reserved", null)]
    [InlineData("suppressed", null)]
    [InlineData("denied", null)]
    [InlineData("unknown", null)]
    [InlineData("menu", "executor.close_menu")]
    public async Task GlobalDailyResumesExactSocialObjectiveWithoutSelectionLease(string scenario, string? expected)
    {
        var repo = new InMemoryStrategyCommitmentRepository();
        using var app = SocialRecoveryApp(repo);
        using var http = app.CreateClient();
        var gift = scenario is "gift" or "giftRetry" or "giftRetryReserved" or "wrongSlot" or "wrongItem" or
            "missingGiftIdentity" or "held" or "reserved";
        var target = SocialObjective(gift);
        var frame = ContactFrame(gift && scenario != "held" ? "gift" : scenario == "lateRetry" ? "late" : scenario);
        // A competing shipment has its own goal binding, not authority to replace an existing target.
        var player = frame.State["player"].Deserialize<JsonObject>()!;
        player["inventory"]!["value"]![0]!["can_be_shipped"] = true;
        frame.State["player"] = JsonSerializer.SerializeToElement(player);
        if (scenario is "retry" or "giftRetry" or "giftRetryReserved" or "lateRetry" or "exhausted" or "stalled")
        {
            BlockSocialApproach(frame);
            target["retry_count"] = scenario == "exhausted" ? "12" : "1";
            target["retry_game_time"] = scenario == "stalled" ? "900" : "850";
        }
        if (scenario == "menu") ShowSocialDialogue(frame);
        if (scenario == "wrongSlot") target["slot_index"] = "1";
        if (scenario == "wrongItem") target["qualified_item_id"] = "(O)18";
        if (scenario == "missingGiftIdentity") target["slot_index"] = "";
        if (scenario == "absent") target["npc_name"] = "Alex";
        frame.StateHash = SnapshotHash.ComputeStateHash(frame.State);
        app.Services.GetRequiredService<StateStore>().Snapshots[frame.StateHash] = frame;
        if (scenario is "reserved" or "giftRetryReserved")
        {
            var ledger = repo.Get(frame);
            Assert.True(repo.UpsertMaterial(frame, new()
            {
                StateHash = frame.StateHash, ExpectedLedgerRevision = ledger.Revision, ReservationId = "held",
                SourceDecisionId = "other", GoalId = "other", Purpose = "craft",
                NodeId = "player:" + ledger.PlayerId, SlotIndex = 2, QualifiedItemId = "(O)24", Quantity = 2
            }).Accepted);
        }
        var (_, plan, queue, ranking) = await ContactPlan(http, frame, target, scenario == "suppressed" ? [target] : []);
        var items = queue["items"]!.AsArray().OfType<JsonObject>().ToArray();
        var filter = ranking["objective_continuation_filter"]!;
        if (scenario is "late" or "lateRetry")
        {
            Assert.Empty(items);
            Assert.True(QueueReplanFilter.ShouldReleaseTimeBlockedRouteContinuation(target, ranking, queue),
                queue["candidate_audit"]?.ToJsonString());
            filter.AsObject().Remove("local_candidate_id");
            Assert.False(QueueReplanFilter.ShouldReleaseTimeBlockedRouteContinuation(target, ranking, queue));
            return;
        }
        Assert.Equal(expected is null, QueueReplanFilter.ShouldReleaseUnavailableContinuation(target, ranking));
        if (expected is null)
        {
            Assert.Empty(items);
            return;
        }
        Assert.True((string?)queue["status"] == "pending", filter.ToJsonString() + plan.ToJsonString());
        Assert.Equal(expected, (string?)items.Last()["option_id"]);
        if (scenario == "menu")
        {
            Assert.True((bool?)filter["exclusive_recovery_override"]);
            return;
        }
        Assert.Equal(1, (int?)filter["selected_candidate_count"]);
        Assert.Equal(scenario == "walk", items.Any(i => (string?)i["option_id"] == "executor.move_to_tile"));
        var selection = SelectedQueueDecisionLease.Create(queue, ranking).CandidateAt(0);
        Assert.Equal((string?)target["option_id"], selection.OptionId);
        if (expected != "executor.wait_ticks") return;
        var retry = QueueReplanFilter.ReadObjectiveContinuation(Assert.Single(items));
        Assert.NotNull(retry);
        Assert.True(JsonNode.DeepEquals(retry, QueueReplanFilter.RefreshAppliedObjectiveContinuation(items[0], target)));
        Assert.Equal("2", (string?)retry["retry_count"]);
        Assert.Equal("900", (string?)retry["retry_game_time"]);
        foreach (var field in new[] { "npc_name", "option_id", "slot_index", "qualified_item_id" })
            Assert.Equal((string?)target[field], (string?)retry[field]);
        var again = await ContactPlan(http, frame, retry);
        Assert.True(QueueReplanFilter.ShouldReleaseUnavailableContinuation(retry, again.Ranking));
        Assert.Empty(again.Queue["items"]!.AsArray());

        var free = ContactFrame(gift ? "gift" : "talk");
        var time = free.State["time"].Deserialize<JsonObject>()!;
        time["time"]!["value"] = 910;
        free.State["time"] = JsonSerializer.SerializeToElement(time);
        free.StateHash = SnapshotHash.ComputeStateHash(free.State);
        app.Services.GetRequiredService<StateStore>().Snapshots[free.StateHash] = free;
        var resumed = await ContactPlan(http, free, retry);
        Assert.Equal("pending", (string?)resumed.Queue["status"]);
        var interaction = Assert.Single(resumed.Queue["items"]!.AsArray());
        Assert.Equal("executor.social_interact", (string?)interaction!["option_id"]);
        Assert.Equal(selection.OptionId, SelectedQueueDecisionLease.Create(resumed.Queue, resumed.Ranking).CandidateAt(0).OptionId);
    }

    private WebApplicationFactory<Program> SocialRecoveryApp(InMemoryStrategyCommitmentRepository repo) =>
        factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<IStrategyCommitmentRepository>();
            services.AddSingleton<IStrategyCommitmentRepository>(repo);
        }));

    private static void BlockSocialApproach(SnapshotEnvelope frame)
    {
        var locations = frame.State["locations"].Deserialize<JsonObject>()!;
        locations["collision_grid"]!["value"]!["notable_tiles"] = JsonSerializer.SerializeToNode(
            new[] { (11, 6), (13, 6), (12, 5), (12, 7) }.Select(t =>
                new { tile_x = t.Item1, tile_y = t.Item2, collision_blocked = true }));
        frame.State["locations"] = JsonSerializer.SerializeToElement(locations);
        var npcs = frame.State["npcs"].Deserialize<JsonObject>()!;
        npcs["social_interaction"]!["value"]![0]!["tile_x"] = 12;
        frame.State["npcs"] = JsonSerializer.SerializeToElement(npcs);
    }

    private static void ShowSocialDialogue(SnapshotEnvelope frame, bool question = false)
    {
        var menus = frame.State["menus"].Deserialize<JsonObject>()!;
        menus["active_menu"]!["value"] = JsonSerializer.SerializeToNode(new
        {
            is_open = true, type = "DialogueBox", event_up = false, is_sleep_prompt = false,
            is_tent_sleep_prompt = false, dialogue_is_question = question,
            dialogue_response_count = question ? 2 : 0,
            dialogue_transitioning = false, dialogue_character_present = true, dialogue_speaker_name = "Lewis"
        });
        menus["sleep_prompt_context"] = JsonSerializer.SerializeToNode(new
            { status = "available", value = new { prompt_open = false } });
        menus["menu_specific_state"] = JsonSerializer.SerializeToNode(new
            { status = "available", value = new { kind = "dialogue" } });
        frame.State["menus"] = JsonSerializer.SerializeToElement(menus);
        var current = frame.State["current_location"].Deserialize<JsonObject>()!;
        current["home_context"] = JsonSerializer.SerializeToNode(new { status = "available", value = new { is_farmhouse = false } });
        frame.State["current_location"] = JsonSerializer.SerializeToElement(current);
    }

    [Theory]
    [InlineData(false, 2, 920, 3)]
    [InlineData(true, 2, 920, 3)]
    [InlineData(false, 11, 920, 12)]
    [InlineData(false, 12, 920, null)]
    [InlineData(false, 2, 950, null)]
    public async Task ClosingAnotherDialoguePreservesSocialRetryHistory(
        bool gift, int attempts, int lastTime, int? expectedNext)
    {
        using var app = SocialRecoveryApp(new InMemoryStrategyCommitmentRepository());
        using var http = app.CreateClient();
        var store = app.Services.GetRequiredService<StateStore>();

        SnapshotEnvelope Observe(bool open)
        {
            var frame = ContactFrame(gift ? "gift" : "talk");
            BlockSocialApproach(frame);
            var clock = frame.State["time"].Deserialize<JsonObject>()!;
            clock["time"]!["value"] = 950;
            frame.State["time"] = JsonSerializer.SerializeToElement(clock);
            if (open) ShowSocialDialogue(frame);
            frame.StateHash = SnapshotHash.ComputeStateHash(frame.State);
            store.Snapshots[frame.StateHash] = frame;
            return frame;
        }

        var target = SocialObjective(gift);
        target["retry_count"] = attempts.ToString();
        target["retry_game_time"] = lastTime.ToString();
        var saved = target.DeepClone();
        var recovery = await ContactPlan(http, Observe(true), target);
        var close = Assert.Single(recovery.Queue["items"]!.AsArray())!.AsObject();
        Assert.Equal("executor.close_menu", (string?)close["option_id"]);
        Assert.False(QueueReplanFilter.CompletesObjectiveContinuation(close, target, "applied"));
        var resumed = QueueReplanFilter.RefreshAppliedObjectiveContinuation(close, target);
        Assert.True(JsonNode.DeepEquals(saved, resumed));

        var next = await ContactPlan(http, Observe(false), resumed);
        var items = next.Queue["items"]!.AsArray();
        if (expectedNext is null)
        {
            Assert.Empty(items);
            Assert.True(QueueReplanFilter.ShouldReleaseUnavailableContinuation(resumed, next.Ranking));
            return;
        }
        var wait = Assert.Single(items)!.AsObject();
        Assert.Equal("executor.wait_ticks", (string?)wait["option_id"]);
        var updated = QueueReplanFilter.RefreshAppliedObjectiveContinuation(wait, resumed);
        Assert.Equal(expectedNext.Value.ToString(), (string?)updated["retry_count"]);
        Assert.Equal("950", (string?)updated["retry_game_time"]);
        foreach (var field in new[] { "npc_name", "option_id", "slot_index", "qualified_item_id" })
            Assert.Equal((string?)saved[field], (string?)updated[field]);
    }

    [Fact]
    public async Task QuestionCannotBeClosedToResumeAnotherContact()
    {
        using var app = SocialRecoveryApp(new InMemoryStrategyCommitmentRepository());
        using var http = app.CreateClient();
        var store = app.Services.GetRequiredService<StateStore>();
        var original = SocialObjective(false);
        var frame = ContactFrame("talk");
        ShowSocialDialogue(frame, question: true);
        frame.StateHash = SnapshotHash.ComputeStateHash(frame.State);
        store.Snapshots[frame.StateHash] = frame;
        var ask = await ContactPlan(http, frame, original);
        Assert.DoesNotContain(ask.Queue["items"]!.AsArray(), i =>
            (string?)i!["option_id"] is "executor.close_menu" or "executor.advance_dialogue" or "executor.social_interact");
    }

    [Fact]
    public async Task AppliedConversationOnlyCompletesTheMatchingPerson()
    {
        using var app = SocialRecoveryApp(new InMemoryStrategyCommitmentRepository());
        using var http = app.CreateClient();
        var store = app.Services.GetRequiredService<StateStore>();
        var original = SocialObjective(false);
        var free = ContactFrame("talk");
        store.Snapshots[free.StateHash] = free;
        var ordinary = await ContactPlan(http, free, original);
        var talk = Assert.Single(ordinary.Queue["items"]!.AsArray())!.AsObject();
        Assert.Equal("executor.social_interact", (string?)talk["option_id"]);
        var other = original.DeepClone().AsObject();
        other["npc_name"] = "Lewis";
        Assert.True(QueueReplanFilter.CompletesObjectiveContinuation(talk, original, "applied"));
        Assert.False(QueueReplanFilter.CompletesObjectiveContinuation(talk, other, "applied"));
        Assert.False(QueueReplanFilter.CompletesObjectiveContinuation(talk, original, "blocked"));
    }
}
