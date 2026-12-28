using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed partial class BackendEndpointTests
{
    private static PolicyEventCandidatePrediction[] GreetingChoices(SnapshotEnvelope frame)
    {
        var candidates = new CandidateOptionAvailabilityEvaluator().Evaluate(frame,
            [new OptionAvailabilityCandidate { OptionId = "social.talk_npc" }, new() { OptionId = "quest.advance" }]);
        return new EventCandidateRanker().Rank(new(), candidates).Where(row => row.Available).ToArray();
    }

    [Theory]
    [InlineData("social.talk_npc")]
    [InlineData("quest.advance")]
    public void JointCalendarReservesTheGreetingOnceAcrossBothOwners(string first)
    {
        var frame = ApproachFrame("report", 4, 12);
        var rows = GreetingChoices(frame);
        var primary = Assert.Single(rows, row => row.OptionId == first);
        var other = Assert.Single(rows, row => row.OptionId != first);
        var plan = new DailyPlanCompiler().CompileJointRequest(new()
        {
            UseJointCalendar = true, StateHash = frame.StateHash, RankedEventCandidates = rows,
            PrimaryCandidateIds = [primary.CandidateId]
        }, frame, 900, 360, 150);
        Assert.Equal(primary.CandidateId, Assert.Single(plan.CandidateAudit, row => row.Decision == "accepted").CandidateId);
        Assert.Contains("daily_plan_mutually_exclusive_decision_already_reserved",
            Assert.Single(plan.CandidateAudit, row => row.CandidateId == other.CandidateId).Reasons);
        Assert.Equal(first == "quest.advance" ? "quest_npc_interact" : "social_interact", plan.Steps.Last().Kind);
    }

    [Theory]
    [InlineData("social.talk_npc", false)]
    [InlineData("quest.advance", false)]
    [InlineData("social.talk_npc", true)]
    [InlineData("quest.advance", true)]
    public void FailedGreetingApproachBlocksBothOwnersButDoesNotGrantTheOthersObjective(string option, bool remote)
    {
        var (stops, objective, _) = StopGreeting(option);
        var ranked = JsonSerializer.SerializeToNode(GreetingChoices(remote
            ? IntroductionRoute(930) : ApproachFrame("report", 4, 12)))!.AsArray();
        Assert.Equal(2, ranked.Count);
        Assert.Single(QueueReplanFilter.FilterRankedCandidates(ranked, objective));
        Assert.Empty(QueueReplanFilter.FilterSuppressedContinuations(ranked, stops));
    }

    internal static (IReadOnlyCollection<JsonObject> Stops, JsonObject Objective, object Released) StopGreeting(string option)
    {
        var frame = ApproachFrame("report", 4, 12);
        var chosen = Assert.Single(GreetingChoices(frame), row => row.OptionId == option);
        var plan = new DailyPlanCompiler().Compile([chosen], frame.StateHash);
        var lease = SelectedQueueDecisionLease.CreateFromPlan(plan, JsonSerializer.SerializeToNode(new
        {
            ranked_event_candidates = new[] { chosen }
        })!.AsObject());
        var contact = lease.CandidateAt(0);
        var loop = typeof(LiveTrainingOptions).Assembly.GetType("Program")!;
        var type = loop.GetNestedType("CropTeacherDailySelection", BindingFlags.NonPublic)!;
        var selection = Activator.CreateInstance(type, 1, plan.GoalId, lease, new HashSet<string>(), "plan", "ranking")!;
        var filter = new JsonObject { ["active"] = true, ["selected_candidate_count"] = 0, ["reason"] = "npc_approach_changed_again" };
        var evidence = new JsonObject { ["contact_arrival_filter"] = filter };
        var result = loop.GetMethod("SuppressUnavailableSelection", BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, [selection, contact, evidence, filter])!;
        var stops = (IReadOnlyCollection<JsonObject>)type.GetProperty("SuppressedForeignContinuations")!.GetValue(result)!;
        Assert.False((bool)evidence["selected_candidate_completed"]!);
        Assert.False(contact.ObjectiveContinuation!.ContainsKey("failed_contact_map"));
        return (stops, contact.ObjectiveContinuation, result);
    }

    [Fact]
    public void OtherPeopleKeepTheirOwnGreetingButOnlyOneIntroductionCanSpendTheSameQuestProgress()
    {
        var frame = ApproachFrame("report", 4, 12);
        var npcs = frame.State["npcs"].Deserialize<JsonObject>()!;
        var rows = npcs["social_interaction"]!["value"]!.AsArray();
        var second = rows[0]!.DeepClone();
        second["name"] = "Leah";
        second["tile_x"] = 9;
        rows.Add(second);
        frame.State["npcs"] = JsonSerializer.SerializeToElement(npcs);
        var quests = frame.State["quests"].Deserialize<JsonObject>()!;
        quests["active_quests"]!["value"]![0]!["per_type_fields"]!["who_to_greet"]!.AsArray().Add("Leah");
        frame.State["quests"] = JsonSerializer.SerializeToElement(quests);
        frame.StateHash = SnapshotHash.ComputeStateHash(frame.State);
        var all = GreetingChoices(frame);
        Assert.Equal(4, all.Length);
        var (stops, _, _) = StopGreeting("quest.advance");
        var kept = QueueReplanFilter.FilterSuppressedContinuations(JsonSerializer.SerializeToNode(all)!.AsArray(), stops);
        Assert.Equal(2, kept.Count);
        Assert.All(kept, row => Assert.Contains("Leah", row!["candidate_id"]!.ToString()));
        foreach (var candidate in all)
            candidate.Rank = candidate.CandidateId switch
            {
                "social:talk:Abigail" => 1,
                "social:talk:Leah" => 3,
                _ => 2
            };
        var compiler = new DailyPlanCompiler();
        var mixed = compiler.Compile(all, frame.StateHash);
        Assert.Equal(["social:talk:Abigail", "quest:9:SocializeQuest:bound:social:talk:Leah"],
            mixed.CandidateAudit.Where(c => c.Decision == "accepted").Select(c => c.CandidateId).ToArray());
        var questsOnly = compiler.Compile(all.Where(c => c.OptionId == "quest.advance"), frame.StateHash);
        Assert.Single(questsOnly.CandidateAudit, c => c.Decision == "accepted");
    }

    [Theory]
    [InlineData("quest_family", "special_order")]
    [InlineData("quest_runtime_type", "SlayMonsterQuest")]
    [InlineData("quest_interaction_kind", "gift")]
    [InlineData("quest_next_action", "report")]
    [InlineData("quest_candidate_id", "quest:other:SocializeQuest")]
    [InlineData("continuation.npc_name", "SomeoneElse")]
    public void FailedTalkDoesNotAbsorbMalformedOrDifferentQuestBindings(string key, string value)
    {
        var (stops, _, _) = StopGreeting("social.talk_npc");
        var quest = GreetingChoices(IntroductionRoute(930)).Single(c => c.OptionId == "quest.advance");
        quest.Parameters.Single(p => p.Name == key).Value = value;
        Assert.Single(QueueReplanFilter.FilterSuppressedContinuations(new JsonArray(JsonSerializer.SerializeToNode(quest)), stops));
    }

    [Theory]
    [InlineData("gift", "social.gift_npc")]
    [InlineData("order", "quest.advance")]
    [InlineData("offer_item", "quest.advance")]
    [InlineData("monster_report", "quest.advance")]
    public void FailedGreetingDoesNotReserveOrSuppressOtherKindsOfContact(string scenario, string option)
    {
        var frame = ApproachFrame(scenario == "monster_report" ? "report" : scenario, 4, 12);
        if (scenario == "monster_report")
        {
            var quests = frame.State["quests"].Deserialize<JsonObject>()!;
            quests["active_quests"]!["value"] = JsonSerializer.SerializeToNode(new[] { new
            {
                id = "contact", quest_type = 4, runtime_type = "SlayMonsterQuest", accepted = true, completed = false,
                per_type_fields = new { available = true, target_npc = "Abigail", monster_name = "Green Slime",
                    number_to_kill = 2, current_count = 2, target_count = 2 }
            } });
            frame.State["quests"] = JsonSerializer.SerializeToElement(quests);
        }
        var npcs = frame.State["npcs"].Deserialize<JsonObject>()!;
        npcs["social_interaction"]!["value"]![0]!["talked_to_today"] = false;
        frame.State["npcs"] = JsonSerializer.SerializeToElement(npcs);
        frame.StateHash = SnapshotHash.ComputeStateHash(frame.State);
        var candidates = new CandidateOptionAvailabilityEvaluator().Evaluate(frame,
            [new OptionAvailabilityCandidate { OptionId = option }]);
        var other = Assert.Single(new EventCandidateRanker().Rank(new(), candidates), row => row.Available);
        if (scenario == "monster_report")
            Assert.Contains(other.Parameters, p => p.Name == "quest_interaction_kind" && p.Value == "report");
        var (stops, _, _) = StopGreeting("social.talk_npc");
        Assert.Single(QueueReplanFilter.FilterSuppressedContinuations(new JsonArray(JsonSerializer.SerializeToNode(other)), stops));
        var talk = GreetingChoices(frame).Single(c => c.OptionId == "social.talk_npc");
        var plan = new DailyPlanCompiler().Compile([talk, other], frame.StateHash);
        Assert.Equal(2, plan.CandidateAudit.Count(c => c.Decision == "accepted"));
    }
}

public sealed partial class CropTeacherSeedPurchaseSettlementTests
{
    [Theory]
    [InlineData("social.talk_npc")]
    [InlineData("quest.advance")]
    public async Task ManagedGreetingFailureSurvivesNewDecisionAndReloadUntilObservedSettledElsewhere(string option)
    {
        using var f = new OwnedWateringFixture(prepareSource: CompleteDailySelectionSurface);
        var (stops, _, choice) = BackendEndpointTests.StopGreeting(option);
        var source = f.Basis.Before;
        await using (var owner = await f.Shared.Files.Open())
        {
            ConfigureJointSelection(f, 2);
            var type = choice.GetType();
            type.GetProperty("TotalDay")!.SetValue(choice, source.State["time"].GetProperty("total_days").GetProperty("value").GetInt32());
            using var handler = new DailyCompositionRankingHandler(f.Shared.Runtime.Handler, ActualWaterSelectionCandidates(f));
            using var http = new HttpClient(handler, disposeHandler: false);
            var result = await ComposeSelection(f, owner, http, 1, source, choice);
            Assert.NotNull(SelectionProperty<object>(result, "Selection"));
        }
        await using var reopened = await f.Shared.Files.Open();
        var restored = (await RestoreSelectionForComposition(reopened, source, null))!;
        var saved = SelectionProperty<IReadOnlyCollection<JsonObject>>(restored, "SuppressedForeignContinuations")!;
        Assert.True(JsonNode.DeepEquals(Assert.Single(stops), Assert.Single(saved)));
        Assert.Single(RefreshContacts(ContactFrame("moving"), saved));
        Assert.Empty(RefreshContacts(ContactFrame(), saved));
        Assert.Empty(SelectionProperty<IReadOnlySet<string>>(restored, "CompletedForeignCandidateIds")!);
    }

    [Theory]
    [InlineData("social", "npc_approach_unverified")]
    [InlineData("quest", "npc_approach_changed_again")]
    [InlineData("social", "ordinary_unavailable")]
    [InlineData("gift", "npc_approach_changed_again")]
    public void UnboundOrOrdinaryReleaseCannotClaimTheSharedGreeting(string kind, string reason)
    {
        // The legacy release fixture does not bind a matching source row and cursor.
        var (_, stops, _) = MissedContact(kind, reason);
        Assert.False(Assert.Single(stops).ContainsKey("failed_greeting"));
    }
}
