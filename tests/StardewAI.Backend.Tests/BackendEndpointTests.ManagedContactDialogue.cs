using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.Infrastructure;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed partial class BackendEndpointTests
{
    private static async Task<(JsonObject Plan, TrainingExecutionRequest Request)> ManagedDialogueClose(
        HttpClient http, LiveTrainingOptions options, SnapshotEnvelope frame, string speaker)
    {
        var program = typeof(LiveTrainingOptions).Assembly.GetType("Program", true)!;
        var build = program.GetMethod("BuildManagedContactCloseAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        var task = (Task)build.Invoke(null, [http, options, 2, "source", JsonSerializer.SerializeToNode(frame)!.AsObject(),
            frame.StateHash, speaker])!;
        await task;
        var result = task.GetType().GetProperty("Result")!.GetValue(task)!;
        string Read(string property) => File.ReadAllText((string)result.GetType().GetProperty(property)!.GetValue(result)!);
        var ranking = JsonNode.Parse(Read("RankingPath"))!.AsObject();
        var lease = SelectedQueueDecisionLease.CreateFromPlan(
            JsonSerializer.Deserialize<SmallModelPlanEnvelope>(Read("ModelPlanPath"))!, ranking);
        var selection = Assert.Single(lease.Candidates);
        Assert.Equal("recovery.stabilize_day", selection.OptionId);
        Assert.Null(selection.ObjectiveContinuation);
        var refreshed = await ManagedContactRefresh(http, options, frame, lease, goal: "daily.closed_loop");
        Assert.False(refreshed.Released);
        Assert.Equal("pending", (string?)refreshed.Queue["status"]);
        var mechanical = Assert.Single(SelectedQueueDecisionLease.Create(refreshed.Queue, ranking).Candidates);
        Assert.Equal(selection.CandidateId, mechanical.CandidateId);
        Assert.Null(mechanical.ObjectiveContinuation);
        var close = Assert.Single(refreshed.Queue["items"]!.AsArray())!.AsObject();
        Assert.Equal("executor.close_menu", (string?)close["option_id"]);
        Assert.Null(QueueReplanFilter.ReadObjectiveContinuation(close));
        var request = (TrainingExecutionRequest)program.GetMethod("BuildExecutionRequest",
            BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null,
            [options, close, frame.StateHash, (string)refreshed.Queue["queue_id"]!, selection.OptionId])!;
        Assert.Equal("managed_contact_dialogue", request.InteractionKind);
        Assert.False(request.SocialContinuationDialogueRecovery);
        return (refreshed.Plan, request);
    }

    private static SnapshotEnvelope ContactDialogueFrame(string change = "")
    {
        var frame = IntroductionFrame(change == "moved" ? 3 : 4, 5, "introduced", false);
        if (change == "player") frame.PlayerId = new() { Status = "available", Value = "2" };
        if (change == "save") frame.SaveId = new() { Status = "available", Value = "other" };
        var time = frame.State["time"].Deserialize<JsonObject>()!;
        if (change != "noDay")
            time["total_days"] = JsonSerializer.SerializeToNode(new { status = "available", value = change == "nextDay" ? 2 : 1 });
        frame.State["time"] = JsonSerializer.SerializeToElement(time);
        ShowSocialDialogue(frame, change == "question");
        var menus = frame.State["menus"].Deserialize<JsonObject>()!;
        var menu = menus["active_menu"]!["value"]!;
        menu["dialogue_character_is_question"] = change is "question" or "nextQuestion";
        menu["dialogue_character_answer_callback_present"] = change == "callback";
        menu["dialogue_transitioning"] = change == "";
        if (change == "unknown") menu.AsObject().Remove("dialogue_character_is_question");
        if (change == "speaker") menu["dialogue_speaker_name"] = "Abigail";
        if (change == "event") menu["event_up"] = true;
        if (change == "responses") menu["dialogue_response_count"] = 2;
        if (change == "closed") menu["is_open"] = false;
        frame.State["menus"] = JsonSerializer.SerializeToElement(menus);
        frame.StateHash = SnapshotHash.ComputeStateHash(frame.State);
        return frame;
    }

    [Fact]
    public async Task ManagedContactClosePrecedesRetryWithoutRetiringThePausedContact()
    {
        using var app = SocialRecoveryApp(new InMemoryStrategyCommitmentRepository());
        using var http = app.CreateClient();
        var store = app.Services.GetRequiredService<StateStore>();
        var options = JointStockOptions(http);
        var root = Directory.CreateTempSubdirectory("managed-contact-close-");
        options.Root = root.FullName;
        Directory.CreateDirectory(options.SnapshotDir);
        try
        {
            var start = IntroductionFrame(4, 5, "adjacent", false);
            store.Snapshots[start.StateHash] = start;
            var target = SocialObjective(false);
            target["npc_name"] = "Lewis";
            var choice = await ContactPlan(http, start, target);
            var contact = Assert.Single(choice.Queue.Deserialize<ActionQueueEnvelope>()!.Items);
            Assert.Equal("executor.social_interact", contact.OptionId);
            var frame = ContactDialogueFrame();
            store.Snapshots[frame.StateHash] = frame;
            var fresh = ContactDialogueFrame("settled");
            Assert.Equal("Lewis", BoundContactDialogue.Match(contact, frame, fresh));
            var (plan, request) = await ManagedDialogueClose(http, options, frame, "Lewis");
            Assert.Equal("Lewis", request.SocialNpcName);
            foreach (var change in new[] { "noDay", "nextDay", "player", "save", "moved" })
                Assert.Null(BoundContactDialogue.Match(contact, frame, ContactDialogueFrame(change)));
            var model = plan.Deserialize<SmallModelPlanEnvelope>()!;
            foreach (var change in new[] { "speaker", "question", "nextQuestion", "responses", "callback", "unknown", "event", "closed" })
            {
                var changed = ContactDialogueFrame(change);
                Assert.Null(BoundContactDialogue.Match(contact, frame, changed));
                Assert.Null(BoundContactDialogue.Match(contact, changed, frame));
                model.StateHash = changed.StateHash;
                var rejected = new ActionQueueCompiler().Compile(model, changed);
                Assert.NotEqual("pending", rejected.Status);
                if (change == "speaker")
                    Assert.Contains("contact_dialogue_speaker_changed", Assert.Single(rejected.Items).BlockingReasons);
            }
            contact.OptionId = "executor.move_to_tile";
            Assert.Null(BoundContactDialogue.Match(contact, frame, fresh));
            contact.OptionId = "executor.social_interact";
            contact.NormalizedCommand.Parameters = [.. contact.NormalizedCommand.Parameters,
                new() { Name = "npc_name", Value = "Abigail" }];
            Assert.Null(BoundContactDialogue.Match(contact, frame, fresh));

            var held = SocialObjective(false);
            held["retry_count"] = "1";
            held["retry_game_time"] = "850";
            var clear = IntroductionFrame(4, 5, "introduced", false);
            store.Snapshots[clear.StateHash] = clear;
            var retry = await ContactPlan(http, clear, held);
            var wait = Assert.Single(retry.Queue["items"]!.AsArray())!.AsObject();
            Assert.Equal("executor.wait_ticks", (string?)wait["option_id"]);
            var resumed = QueueReplanFilter.ReadObjectiveContinuation(wait)!;
            Assert.Equal("Abigail", (string?)resumed["npc_name"]);
            Assert.Equal("2", (string?)resumed["retry_count"]);
        }
        finally { root.Delete(true); }
    }
}
