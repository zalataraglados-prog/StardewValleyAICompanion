using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;
using StardewAI.Core.Execution;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed class NativeNpcQuestionRecoveryTests
{
    [Theory]
    [InlineData("", "positive")]
    [InlineData("alex_native_structure", "summer_Wed_01_01")]
    [InlineData("alex_page_break", "Wed_01_01")]
    [InlineData("alex_stale_carpenter", "summer_Wed_01_01")]
    [InlineData("alex_stale_blacksmith", "summer_Wed_01_01")]
    [InlineData("alex_stale_sleep", "summer_Wed_01_01")]
    [InlineData("alex_stale_tent_sleep", "summer_Wed_01_01")]
    [InlineData("haley_same_key", "summer_Sat_12")]
    [InlineData("haley_shadowed_friendship", "summer_Sat_12")]
    [InlineData("haley_distinct_seen", "summer_Sat_12")]
    [InlineData("sam_distinct_seen", "Wed_20")]
    [InlineData("abigail_numeric_portrait", "Sun_18")]
    public void NativeNpcQuestionCompilesThroughMandatoryRecoveryInsteadOfClosingIt(string mutation, string expectedResponseKey)
    {
        var snapshot = NpcQuestionSnapshot(mutation);
        var availability = new CandidateOptionAvailabilityEvaluator().Evaluate(
            snapshot, ["recovery.stabilize_day"], includeExecutorCalibrationOptions: true);
        var ranking = StageOneMandatoryMenuRecovery.BuildRanking(availability, "grandpa_evaluation_max_score");
        var selected = StageOneMandatoryMenuRecovery.TrySelect(ranking);
        Assert.True(selected is not null, JsonSerializer.Serialize(ranking));
        Assert.Equal(NativeNpcQuestionRecovery.CandidateKind, selected.Kind);
        Assert.Contains(selected.Parameters, row => row.Name == "dialogue_response_key" && row.Value == expectedResponseKey);
        var plan = new DailyPlanCompiler().Compile([selected], snapshot.StateHash, maxCandidates: 1);
        var queue = new ActionQueueCompiler().Compile(plan, snapshot);
        Assert.Equal("pending", queue.Status);
        Assert.Single(queue.Items);
        Assert.Equal("executor.choose_dialogue_response", queue.Items[0].OptionId);
        Assert.All(queue.Items, item => Assert.Equal("pending", item.Status));
        Assert.False(availability.Options.Single().EventCandidates.Single(row => row.Kind == "recovery_close_menu").Available);
    }

    [Theory]
    [InlineData("event")]
    [InlineData("speaker")]
    [InlineData("source")]
    [InlineData("unreadable")]
    [InlineData("callback")]
    [InlineData("extra_action")]
    [InlineData("quick_response")]
    [InlineData("transition")]
    [InlineData("location_question")]
    [InlineData("character_missing")]
    [InlineData("character_unknown")]
    [InlineData("sleep_prompt")]
    [InlineData("tent_sleep_prompt")]
    [InlineData("haley_conflicting_reply")]
    [InlineData("haley_extra_action")]
    public void NativeNpcQuestionDoesNotWidenOtherDialogueContracts(string mutation)
    {
        var snapshot = NpcQuestionSnapshot(mutation);
        Assert.Null(NativeNpcQuestionRecovery.Candidate(snapshot));
    }

    [Fact]
    public void NpcQuestionRanksOnlyFriendshipChangesReachableByNativeResponseKey()
    {
        var evidence = NativeNpcQuestionRecovery.Read(NpcQuestionSnapshot("haley_shadowed_friendship"))!;
        Assert.Equal(20, evidence.Responses[3].FriendshipChange);
        Assert.Equal(10, evidence.BestAnswer()!.FriendshipChange);
        var identity = evidence.Identity();
        evidence.Responses[2].FriendshipChange = 15;
        Assert.NotEqual(identity, evidence.Identity());
        Assert.Equal("summer_Sat_13", evidence.BestAnswer()!.Key);
    }

    [Fact]
    public void NpcQuestionUsesTheFirstMatchingKeyForTheObservedSeenMarker()
    {
        var evidence = Assert.IsType<NativeNpcQuestionEvidence>(
            NativeNpcQuestionRecovery.Read(NpcQuestionSnapshot("sam_distinct_seen")));
        var selected = Assert.IsType<NativeNpcQuestionAnswer>(evidence.BestAnswer());
        Assert.Equal("Wed_20", selected.Key);
        Assert.Equal("20", selected.SeenId);
        Assert.Equal(30, selected.FriendshipChange);

        var identity = evidence.Identity();
        (evidence.Responses[0], evidence.Responses[2]) = (evidence.Responses[2], evidence.Responses[0]);
        Assert.NotEqual(identity, evidence.Identity());
        Assert.Equal("8821", evidence.BestAnswer()!.SeenId);
    }

    [Fact]
    public void NpcQuestionIdentityBindsEffectsAndRejectsAChangedOrInferiorAnswer()
    {
        var original = NpcQuestionSnapshot();
        var evidence = NativeNpcQuestionRecovery.Read(original)!;
        Assert.True(NativeNpcQuestionRecovery.Matches(original, evidence.Identity(), "positive"));
        Assert.False(NativeNpcQuestionRecovery.Matches(original, evidence.Identity(), "negative"));
        var changed = NpcQuestionSnapshot("effect");
        Assert.False(NativeNpcQuestionRecovery.Matches(changed, evidence.Identity(), "positive"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("stale_sleep_key")]
    [InlineData("stale_tent_key")]
    public void AnsweredNativeQuestionWithProvenStaleResponsesCanAdvanceOrdinaryReply(string mutation)
    {
        var snapshot = NpcAnsweredDialogueSnapshot(mutation);
        var availability = new CandidateOptionAvailabilityEvaluator().Evaluate(
            snapshot, ["recovery.stabilize_day"], includeExecutorCalibrationOptions: true);
        var close = availability.Options.Single().EventCandidates.Single(row => row.Kind == "recovery_close_menu");
        Assert.True(close.Available, string.Join(";", close.BlockReasons));
        var ranking = StageOneMandatoryMenuRecovery.BuildRanking(availability, "daily.closed_loop");
        var selected = StageOneMandatoryMenuRecovery.TrySelect(ranking);
        Assert.NotNull(selected);
        Assert.Equal("recovery_close_menu", selected.Kind);
        var plan = new DailyPlanCompiler().Compile([selected], snapshot.StateHash, maxCandidates: 1);
        var queue = new ActionQueueCompiler().Compile(plan, snapshot);
        Assert.Equal("pending", queue.Status);
        Assert.Single(queue.Items);
        Assert.Equal("executor.close_menu", queue.Items[0].OptionId);
        Assert.Equal("pending", queue.Items[0].Status);
    }

    [Theory]
    [InlineData("question")]
    [InlineData("native_question")]
    [InlineData("missing_witness")]
    [InlineData("null_witness")]
    [InlineData("callback")]
    [InlineData("missing_callback_witness")]
    [InlineData("event")]
    [InlineData("speaker")]
    [InlineData("character_missing")]
    [InlineData("sleep")]
    [InlineData("tent")]
    [InlineData("native_question_zero_responses")]
    [InlineData("callback_zero_responses")]
    public void StaleResponseExceptionCannotAdvanceQuestionsCallbacksOrUnprovenMenus(string mutation)
    {
        var snapshot = NpcAnsweredDialogueSnapshot(mutation);
        var availability = new CandidateOptionAvailabilityEvaluator().Evaluate(
            snapshot, ["recovery.stabilize_day"], includeExecutorCalibrationOptions: true);
        var close = availability.Options.Single().EventCandidates.Single(row => row.Kind == "recovery_close_menu");
        Assert.False(close.Available);
    }

    [Theory]
    [InlineData("Yes!$h", true)]
    [InlineData("Plain text.$8", true)]
    [InlineData("Plain text.$12#$b#Next page.", true)]
    [InlineData("Text.$8suffix", false)]
    [InlineData("Text.$8#$t topic 4", false)]
    [InlineData("Thanks!$h#$e#Keep talking.", true)]
    [InlineData("$e#Only text.$neutral", true)]
    [InlineData("Only text.$s#$e", true)]
    [InlineData("Native reply.#$b#Next page.$h", true)]
    [InlineData("Native reply.#$b#Next page.#$e#Last page.", true)]
    [InlineData("Text# $b#Next page.", false)]
    [InlineData("Text#$b parameter#Next page.", false)]
    [InlineData("Text#$bNext page.", false)]
    [InlineData("Text#$b#$t topic 4", false)]
    [InlineData("$e", true)]
    [InlineData("No.$a^Another answer.$a#$e#Go away.$a", true)]
    [InlineData("No.$a#$eAnother page", false)]
    [InlineData("No.$a#$e reward", false)]
    [InlineData("$extra", false)]
    [InlineData("Inline$e", false)]
    [InlineData("Text# $e#More", false)]
    [InlineData("Text#$e#prefix$action AddMoney 100", false)]
    [InlineData("Text#$e#$t topic 4", false)]
    [InlineData("Text#$e#$q 1 next", false)]
    [InlineData("Text#$e#%item object 72 1", false)]
    [InlineData("%item object 72 1", false)]
    [InlineData("[72]", false)]
    [InlineData("$action AddMoney 100", false)]
    [InlineData("$q 1 next", false)]
    public void NpcReplyRequiresOnlyTextAndPortraitEffects(string reply, bool allowed) =>
        Assert.Equal(allowed, NativeNpcQuestionEvidence.IsDisplayOnlyReply(reply));

    private static SnapshotEnvelope NpcAnsweredDialogueSnapshot(string mutation)
    {
        // Observed post-answer native state: isQuestion=false with responses[3]
        // still populated. The getter witness is a new read-only fact, never
        // inferred from or written into historical snapshots.
        var snapshot = NpcQuestionSnapshot("alex_native_structure");
        var menus = JsonNode.Parse(snapshot.State["menus"].GetRawText())!.AsObject();
        var active = menus["active_menu"]!["value"]!.AsObject();
        active["dialogue_is_question"] = false;
        active["dialogue_character_is_question"] = false;
        active["dialogue_character_answer_callback_present"] = false;
        active["is_tent_sleep_prompt"] = false;
        active["dialogue_safety_timer"] = -66;
        if (mutation == "stale_sleep_key") active["last_question_key"] = "Sleep";
        if (mutation == "stale_tent_key") active["last_question_key"] = "SleepTent";
        if (mutation == "question") active["dialogue_is_question"] = true;
        if (mutation is "native_question" or "native_question_zero_responses") active["dialogue_character_is_question"] = true;
        if (mutation == "missing_witness") active.Remove("dialogue_character_is_question");
        if (mutation == "null_witness") active["dialogue_character_is_question"] = null;
        if (mutation is "callback" or "callback_zero_responses") active["dialogue_character_answer_callback_present"] = true;
        if (mutation == "missing_callback_witness") active.Remove("dialogue_character_answer_callback_present");
        if (mutation == "event") active["event_up"] = true;
        if (mutation == "speaker") active["dialogue_speaker_name"] = "";
        if (mutation == "character_missing") active["dialogue_character_present"] = false;
        if (mutation == "sleep") active["is_sleep_prompt"] = true;
        if (mutation == "tent") active["is_tent_sleep_prompt"] = true;
        if (mutation.EndsWith("_zero_responses", StringComparison.Ordinal)) active["dialogue_response_count"] = 0;
        menus["menu_specific_state"]!["value"]!["npc_question"]!["ordinary_question"] = false;
        snapshot.State["menus"] = JsonSerializer.SerializeToElement(menus);
        return snapshot;
    }

    private static SnapshotEnvelope NpcQuestionSnapshot(string mutation = "")
    {
        var snapshot = DialogueMenuRecoverySnapshot(isQuestion: true, responseCount: 3, speakerName: "Alex");
        var menus = JsonNode.Parse(snapshot.State["menus"].GetRawText())!.AsObject();
        var active = menus["active_menu"]!["value"]!.AsObject();
        var evidence = new NativeNpcQuestionEvidence
        {
            Speaker = "Alex", OrdinaryQuestion = true,
            Responses =
            [
                new() { Key = "negative", SeenId = "qid", FriendshipChange = -20, Reply = "No.$a" },
                new() { Key = "neutral", SeenId = "qid", FriendshipChange = 0, Reply = "Maybe." },
                new() { Key = "positive", SeenId = "qid", FriendshipChange = 20, Reply = "Thank you!$h" }
            ]
        };
        if (mutation == "alex_page_break")
        {
            evidence.Responses =
            [
                new() { Key = "Wed_01_02", SeenId = "6", FriendshipChange = 0, Reply = "One reply." },
                new() { Key = "Wed_01_01", SeenId = "5", FriendshipChange = 15, Reply = "Another reply.#$b#Second page." },
                new() { Key = "Wed_01_03", SeenId = "5", FriendshipChange = 0, Reply = "Last reply." }
            ];
        }
        else if (mutation.StartsWith("alex_", StringComparison.Ordinal))
        {
            // Native 43rd-frame response identities/effects and reply control-token
            // structure. Display prose is synthetic; no original frame is rewritten.
            evidence.Responses =
            [
                new() { Key = "summer_Wed_01_01", SeenId = "52", FriendshipChange = 30, Reply = "Thanks!$h#$e#Keep talking." },
                new() { Key = "summer_Wed_01_02", SeenId = "52", FriendshipChange = 0, Reply = "Maybe.$u" },
                new() { Key = "summer_Wed_01_03", SeenId = "53", FriendshipChange = -50, Reply = "No.$a^Another answer.$a#$e#Go away.$a" }
            ];
        }
        if (mutation.StartsWith("haley_", StringComparison.Ordinal))
        {
            // Retained native key order, seen IDs and friendship effects.
            evidence.Speaker = "Haley";
            active["dialogue_speaker_name"] = "Haley";
            active["dialogue_response_count"] = 4;
            evidence.Responses =
            [
                new() { Key = "summer_Sat_12", SeenId = "42", FriendshipChange = 10, Reply = "Sounds like a lot of work." },
                new() { Key = "summer_Sat_12", SeenId = "42", FriendshipChange = 10, Reply = "Sounds like a lot of work." },
                new() { Key = "summer_Sat_13", SeenId = "43", FriendshipChange = -10, Reply = "Don't do that!$a" },
                new() { Key = "summer_Sat_12", SeenId = "42", FriendshipChange = 10, Reply = "Sounds like a lot of work." }
            ];
            if (mutation == "haley_distinct_seen") evidence.Responses[3].SeenId = "44";
            if (mutation == "haley_shadowed_friendship") evidence.Responses[3].FriendshipChange = 20;
            if (mutation == "haley_conflicting_reply") evidence.Responses[3].Reply = "A different reply.";
            if (mutation == "haley_extra_action") evidence.Responses[3].Reply = "$action AddMoney 100";
        }
        if (mutation == "sam_distinct_seen")
        {
            evidence.Speaker = "Sam";
            active["dialogue_speaker_name"] = "Sam";
            active["dialogue_response_count"] = 4;
            const string reply = "That's a good idea. Thanks!$h";
            evidence.Responses =
            [
                new() { Key = "Wed_20", SeenId = "20", FriendshipChange = 30, Reply = reply },
                new() { Key = "Wed_20", SeenId = "8820", FriendshipChange = 30, Reply = reply },
                new() { Key = "Wed_20", SeenId = "8821", FriendshipChange = 30, Reply = reply },
                new() { Key = "Wed_19", SeenId = "19", FriendshipChange = -50, Reply = "Don't ask me again.$a" }
            ];
        }
        if (mutation == "abigail_numeric_portrait")
        {
            evidence.Speaker = "Abigail";
            active["dialogue_speaker_name"] = "Abigail";
            active["dialogue_response_count"] = 5;
            evidence.Responses =
            [
                new() { Key = "Sun_17", SeenId = "17", FriendshipChange = 0, Reply = "Interesting." },
                new() { Key = "Sun_18", SeenId = "18", FriendshipChange = 40, Reply = "That is interesting!$h" },
                new() { Key = "Sun_17", SeenId = "17", FriendshipChange = 0, Reply = "Interesting." },
                new() { Key = "Sun_17", SeenId = "18", FriendshipChange = 0, Reply = "Interesting." },
                new() { Key = "Sun_nothing", SeenId = "17", FriendshipChange = 30, Reply = "Not worth being upset about.$8" }
            ];
        }
        if (mutation == "event") active["event_up"] = true;
        if (mutation == "speaker") evidence.Speaker = "Lewis";
        if (mutation == "source") evidence.Source = "guessed_effects";
        if (mutation == "callback") evidence.OrdinaryQuestion = false;
        if (mutation == "extra_action") evidence.Responses[2].Reply = "$action AddMoney 100";
        if (mutation == "quick_response") evidence.Responses[2].SeenId = "";
        if (mutation == "transition") active["dialogue_transitioning"] = true;
        if (mutation == "location_question")
        {
            // A location question has no characterDialogue; a stale key alone
            // cannot turn a real NPC's question into a location-owned one.
            active["last_question_key"] = "carpenter";
            active["dialogue_character_present"] = false;
            evidence.OrdinaryQuestion = false;
        }
        if (mutation == "character_missing") active["dialogue_character_present"] = false;
        if (mutation == "character_unknown") active.Remove("dialogue_character_present");
        if (mutation == "sleep_prompt") active["is_sleep_prompt"] = true;
        if (mutation == "tent_sleep_prompt") active["is_tent_sleep_prompt"] = true;
        var staleKey = mutation switch
        {
            "alex_stale_carpenter" => "carpenter",
            "alex_stale_blacksmith" => "Blacksmith",
            "alex_stale_sleep" => "Sleep",
            "alex_stale_tent_sleep" => "SleepTent",
            _ => null
        };
        if (staleKey is not null) active["last_question_key"] = staleKey;
        if (mutation == "effect") evidence.Responses[0].FriendshipChange = 25;
        menus["menu_specific_state"]!["value"] = JsonSerializer.SerializeToNode(new { npc_question = evidence });
        if (mutation == "unreadable") menus["menu_specific_state"]!["status"] = "unavailable";
        snapshot.State["menus"] = JsonSerializer.SerializeToElement(menus);
        return snapshot;
    }
    private static SnapshotEnvelope DialogueMenuRecoverySnapshot(
        bool eventUp = false,
        bool isQuestion = false,
        int responseCount = 0,
        bool characterPresent = true,
        string? speakerName = "Lewis",
        string? lastQuestionKey = null,
        bool isSleepPrompt = false,
        bool transitioning = false)
    {
        var speakerField = speakerName is null
            ? ""
            : ",\"dialogue_speaker_name\":\"" + speakerName.Replace("\"", "\\\"") + "\"";
        var lastQkField = string.IsNullOrWhiteSpace(lastQuestionKey)
            ? ""
            : ",\"last_question_key\":\"" + lastQuestionKey.Replace("\"", "\\\"") + "\"";

        var json = """
        {
          "time": {
            "time": {"value":2300,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "player": {
            "location_id": {"value":"Town","status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "tile_x": {"value":3,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "tile_y": {"value":9,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "current_item_qualified_id": {"value":"","status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "active_object_qualified_id": {"value":"","status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "energy": {"value":270,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "current_location": {
            "home_context": {"value":{"home_available":true,"home_location_id":"FarmHouse","current_location_id":"Town","current_location_is_home":false,"entry_tile_x":3,"entry_tile_y":9,"bed_tile_x":3,"bed_tile_y":8,"bed_tile_has_bed":true,"sleep_executor_enabled":true},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "menus": {
            "active_menu": {"value":{
              "is_open":true,
              "type":"DialogueBox",
              "full_type":"StardewValley.Menus.DialogueBox",
              "is_sleep_prompt":IS_SLEEP,
              "event_up":EVENT_UP,
              "dialogue_is_question":IS_QUESTION,
              "dialogue_response_count":RESPONSE_COUNT,
              "dialogue_transitioning":TRANSITIONING,
              "dialogue_safety_timer":0,
              "dialogue_character_present":CHAR_PRESENT,
              "dialogue_typing":true,
              "dialogue_finished":false
              SPEAKER
              LAST_QK
            },"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "menu_specific_state": {"value":{},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "sleep_prompt_context": {"value":{"prompt_open":false,"can_confirm_sleep":false,"confirm_executor_enabled":false,"confirm_action_key":"Sleep_Yes"},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "locations": {
            "collision_grid": {"value":{"location_id":"Town","width":12,"height":12,"notable_tiles":[]},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "route_action_branch_coverage": {"value":{"rows":[]},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          }
        }
        """
            .Replace("EVENT_UP", eventUp ? "true" : "false")
            .Replace("IS_QUESTION", isQuestion ? "true" : "false")
            .Replace("RESPONSE_COUNT", responseCount.ToString())
            .Replace("CHAR_PRESENT", characterPresent ? "true" : "false")
            .Replace("SPEAKER", speakerField)
            .Replace("LAST_QK", lastQkField)
            .Replace("IS_SLEEP", isSleepPrompt ? "true" : "false")
            .Replace("TRANSITIONING", transitioning ? "true" : "false");
        return new SnapshotEnvelope { StateHash = new string('a', 64), State = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)! };
    }

}
