using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;
using StardewAI.RuntimePrimitives;
using StardewAI.RuntimeTestHarness;

namespace StardewAI.Core.Tests;

public sealed partial class SocialTransparentPlanningTests
{
    [Theory]
    [InlineData(false, 1, "Abigail", 120)]
    [InlineData(false, 1, "Other", 20)]
    [InlineData(false, 2, "Abigail", 20)]
    [InlineData(false, 0, null, 20)]
    [InlineData(true, 1, "Abigail", 20)]
    public void OnlyFinalGreetingIncludesQuestRewardInTalkQueue(bool completed, int remaining, string? target, int total)
    {
        var final = SocialGreetingTransition.IsFinal(completed, remaining, target, "Abigail");
        var transition = SocialGreetingTransition.Project(0, final ? 1 : 0, false, false, false, 2249, true);
        Assert.Equal(total, transition.Total);
        var snapshot = GreetingFrame(transition.Total, false);
        var availability = new CandidateOptionAvailabilityEvaluator().Evaluate(snapshot, ["social.talk_npc"]);
        var candidate = Assert.Single(availability.Options[0].SocialCandidates);
        Assert.True(candidate.Available);
        var plan = new DailyPlanCompiler().Compile([ToPrediction(candidate, "social.talk_npc")], snapshot.StateHash);
        var queue = new ActionQueueCompiler().Compile(plan, snapshot);
        var action = Assert.Single(queue.Items.Where(i => i.OptionId == "executor.social_interact"));
        Assert.Equal("pending", action.Status);
        var parameters = action.NormalizedCommand.Parameters;
        Assert.Contains(parameters, p => p.Name == "expected_friendship_delta" && p.Value == total.ToString());
        Assert.Contains(parameters, p => p.Name == "expected_friendship_points_after" && p.Value == total.ToString());
    }

    [Theory]
    [InlineData(0, 0, false, false, false, 0, 20)]
    [InlineData(0, 1, false, false, false, 100, 20)]
    [InlineData(0, 1, true, true, false, 110, 66)]
    [InlineData(1000, 1, false, true, true, 72, 14)]
    [InlineData(2728, 1, false, false, false, 21, 0)]
    [InlineData(2729, 1, false, false, false, 0, 20)]
    [InlineData(2700, 2, false, false, false, 49, 0)]
    [InlineData(0, 2, false, false, false, 200, 20)]
    public void GreetingAppliesEachChangeSeparately(int points, int quests, bool blessing, bool book, bool spouse,
        int reward, int conversation)
    {
        var t = SocialGreetingTransition.Project(points, quests, blessing, book, spouse, 2749, true);
        Assert.Equal(reward, t.RewardDelta);
        Assert.Equal(conversation, t.ConversationDelta);
        Assert.Equal(0, SocialGreetingTransition.Project(points, quests, blessing, book, spouse, 2749, false).Total);
    }

    [Theory]
    [InlineData(0, 20, 20, 0, true, true)]
    [InlineData(0, 20, 120, 0, true, false)]
    [InlineData(0, 120, 120, 0, true, false)]
    [InlineData(1, 120, 120, 1, true, true)]
    [InlineData(1, 120, 120, 0, true, false)]
    [InlineData(1, 120, 120, 1, false, false)]
    [InlineData(1, 20, 120, 1, true, false)]
    [InlineData(1, 120, 119, 1, true, false)]
    [InlineData(1, 120, 121, 1, true, false)]
    [InlineData(1, null, 120, 1, true, false)]
    public void GreetingRequiresExactRequestObservedDeltaAndNativeCompletion(
        int quests, int? request, int observed, int completed, bool talked, bool verified)
    {
        var transition = SocialGreetingTransition.Project(0, quests, false, false, false, 2249, true);
        Assert.Equal(verified, transition.Matches(request, observed, completed, talked));
    }

    [Fact]
    public void FinalGreetingRecordsActualCollateralChangesAndDoesNotScheduleAnotherTalk()
    {
        var t = SocialGreetingTransition.Project(0, 1, false, false, false, 2249, true);
        var receipt = new TrainingExecutionResult
        {
            SocialNpcName = "Abigail", SocialFriendshipPointsBefore = 0, SocialFriendshipPointsAfter = 120,
            ChangedFacts = [new() { Path = "npcs.friendships.Abigail.points", Before = "0", After = "120" }]
        };
        SocialGreetingReceipt.Append(receipt, t, [("9", false)],
            new Dictionary<string, int> { ["Abigail"] = 0, ["Other"] = 2700, ["Unchanged"] = 2749, ["Unknown"] = 20 },
            name => name switch { "Abigail" => 120, "Other" or "Unchanged" => 2749, _ => null });
        Assert.True(receipt.QuestCompletedAfter);
        Assert.False(receipt.QuestPresentAfter);
        Assert.Equal("9", receipt.QuestId);
        Assert.Contains("quest_friendship_delta=100;conversation_delta=20", receipt.ObservedEffect);
        Assert.Equal(3, receipt.ChangedFacts.Length);
        Assert.Single(receipt.ChangedFacts.Where(f => f.Path == "npcs.friendships.Abigail.points"));
        Assert.Contains(receipt.ChangedFacts, f => f.Path == "npcs.friendships.Other.points" && f.After == "2749");
        var options = new CandidateOptionAvailabilityEvaluator().Evaluate(GreetingFrame(0, true), ["social.talk_npc"]);
        Assert.DoesNotContain(options.Options[0].SocialCandidates, c => c.Available);
    }

    private static SnapshotEnvelope GreetingFrame(int delta, bool talked)
    {
        var frame = CompleteSocialSnapshot();
        var npcs = JsonSerializer.SerializeToNode(frame.State["npcs"])!;
        var npc = npcs["social_interaction"]!["value"]![0]!;
        var points = talked ? 120 : 0;
        npc["friendship_row_exists"] = talked;
        npc["friendship_points"] = points;
        npc["talked_to_today"] = talked;
        npc["expected_talk_friendship_delta"] = delta;
        npc["expected_talk_friendship_points_after"] = points + delta;
        npcs["friendships"]!["value"] = talked
            ? JsonSerializer.SerializeToNode(new[] { new { npc_name = "Abigail", points, talked_to_today = true } })
            : new JsonArray();
        frame.State["npcs"] = JsonSerializer.SerializeToElement(npcs);
        frame.StateHash = SnapshotHash.ComputeStateHash(frame.State);
        return frame;
    }
}
