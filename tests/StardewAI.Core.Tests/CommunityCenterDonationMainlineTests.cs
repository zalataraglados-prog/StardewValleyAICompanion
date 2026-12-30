using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed class CommunityCenterDonationMainlineTests
{
    [Fact]
    public void BlockedRewardDoesNotHideAvailableDonation()
    {
        var original = Snapshot(completedBefore: 1);
        var root = JsonSerializer.SerializeToNode(
            original.State,
            JsonOptions)!.AsObject();
        var progress = root["world_progress"]!["community_center"]!["value"]!;
        progress["bundle_data_row_count"] = 2;
        progress["projected_bundle_row_count"] = 2;
        progress["bundle_rows"]!.AsArray().Add(JsonNode.Parse("""
        {
          "projection_status":"exact",
          "bundle_data_key":"Crafts Room/13",
          "bundle_id":13,
          "area_id":1,
          "area_name":"Crafts Room",
          "complete":true,
          "reward_available":true,
          "note_appears":true,
          "note_tile_x":12,
          "note_tile_y":10,
          "interaction_tile_x":12,
          "interaction_tile_y":10,
          "area_mutex_locked":false,
          "reward":{
            "projection_status":"exact",
            "item_id":"465",
            "qualified_item_id":"(O)465",
            "runtime_type":"StardewValley.Object",
            "quality":0,
            "stack":20,
            "inventory_accepts_reward":false,
            "claim_mode":"junimo_note_present_button",
            "interaction_tile_x":12,
            "interaction_tile_y":10,
            "action_status":"ready"
          },
          "ingredients":[],
          "donation_candidates":[]
        }
        """));
        var state = root.Deserialize<Dictionary<string, JsonElement>>(
            JsonOptions)!;
        var snapshot = new SnapshotEnvelope
        {
            StateHash = SnapshotHash.ComputeStateHash(state),
            GameTick = original.GameTick,
            RealTimestamp = original.RealTimestamp,
            Completeness = original.Completeness,
            State = state
        };

        var availability = new CandidateOptionAvailabilityEvaluator().Evaluate(
            snapshot,
            new[] { "community_center.donate_bundle_items" },
            true);
        var candidates = Assert.Single(availability.Options).EventCandidates;

        Assert.Contains(candidates, candidate =>
            candidate.Kind == "claim_community_center_bundle_reward" &&
            !candidate.Available);
        Assert.Contains(candidates, candidate =>
            candidate.Kind == "donate_community_center_item" &&
            candidate.Available);
    }

    [Fact]
    public void DonationParameterProtocolRejectsDuplicateOrMalformedIdentity()
    {
        var parameters = new[]
        {
            ProtocolParameter("bundle_data_key", "Pantry/0"),
            ProtocolParameter("bundle_id", "0"),
            ProtocolParameter("bundle_area_id", "0"),
            ProtocolParameter("bundle_ingredient_index", "1"),
            ProtocolParameter("qualified_item_id", "(O)24"),
            ProtocolParameter("required_stack", "2")
        };

        Assert.True(
            CommunityCenterDonationParameterProtocol.TryParseExecution(
                parameters,
                out var projection));
        Assert.Equal("Pantry/0", projection.Binding.BundleDataKey);
        Assert.Equal(1, projection.Binding.BundleIngredientIndex);
        Assert.Equal(2, projection.Binding.RequiredStack);

        Assert.False(
            CommunityCenterDonationParameterProtocol.TryParseExecution(
                parameters.Concat(new[]
                {
                    ProtocolParameter("required_stack", "2")
                }),
                out _));
        Assert.False(
            CommunityCenterDonationParameterProtocol.TryParseExecution(
                parameters.Select(parameter =>
                    parameter.Name == "bundle_id"
                        ? ProtocolParameter(parameter.Name, "not-an-integer")
                        : parameter),
                out _));
    }

    private static SmallModelActionParameter ProtocolParameter(
        string name,
        string value) => new()
        {
            Name = name,
            Value = value
        };

    [Fact]
    public void RuntimeWaitsForNativeFinalStarFlagBeforeCompletingLastDonation()
    {
        var source = File.ReadAllText(FindRepositoryFile(
            "tools", "StardewAI.RuntimeTestHarness",
            "ModEntry.CommunityCenter.cs"));

        Assert.Contains(
            "Game1.player.mailReceived.Contains(\"ccIsComplete\")",
            source,
            StringComparison.Ordinal);
        Assert.Contains(
            "Junimo.returnToJunimoHutToFetchStar_ccIsComplete_received",
            source,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "mailReceived.Add(\"ccIsComplete\")",
            source,
            StringComparison.Ordinal);
    }

    [Fact]
    public void FirstJunimoNoteFlowsThroughExistingInteractExecutor()
    {
        var snapshot = FirstNoteSnapshot();
        var availability = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(
                snapshot,
                new[] { "community_center.donate_bundle_items" },
                true);
        var candidate = Assert.Single(
            Assert.Single(availability.Options).EventCandidates);

        Assert.True(candidate.Available, string.Join(";", candidate.BlockReasons));
        Assert.Equal("read_first_junimo_note", candidate.Kind);
        Assert.Contains("menus.active_menu.is_open=false", candidate.ExpectedEffect, StringComparison.Ordinal);
        Assert.DoesNotContain("type=JunimoNoteMenu", candidate.ExpectedEffect, StringComparison.Ordinal);
        Assert.Equal(10, candidate.TileX);
        Assert.Equal(10, candidate.TileY);
        AssertParameter(candidate.Parameters, "stand_tile_x", "9");
        AssertParameter(candidate.Parameters, "bundle_area_id", "1");
        AssertParameter(
            candidate.Parameters,
            "interaction_kind",
            "community_center_note");

        var plan = new DailyPlanCompiler().Compile(
            new EventCandidateRanker().Rank(
                new BaselineTrainingReport(),
                availability),
            snapshot.StateHash);
        var step = Assert.Single(plan.Steps);
        Assert.Equal("interact", step.Kind);
        Assert.Equal(candidate.ExpectedEffect, Assert.Single(step.ExpectedEffects));
        Assert.Contains("native_JunimoNoteMenu_setUpMenu_then_exit_owned_menu", step.SafetyConstraints);
        Assert.Contains(
            "native_CommunityCenter_checkAction_only",
            step.SafetyConstraints);

        var queue = new ActionQueueCompiler().Compile(plan, snapshot);
        var item = Assert.Single(queue.Items);
        Assert.True(
            queue.Status == "pending",
            string.Join(";", item.BlockingReasons));
        Assert.Equal("executor.interact", item.OptionId);
        Assert.Empty(item.BlockingReasons);
        AssertParameter(item.NormalizedCommand.Parameters, "expected_effect", candidate.ExpectedEffect);
        AssertParameter(
            item.NormalizedCommand.Parameters,
            "expected_action_type",
            "CommunityCenterBundleNote");
    }

    [Fact]
    public void FirstJunimoNoteRuntimeUsesNativeCheckActionWithoutMailWrites()
    {
        var source = File.ReadAllText(FindRepositoryFile(
            "tools",
            "StardewAI.RuntimeTestHarness",
            "ModEntry.CommunityCenterFirstNote.cs"));

        Assert.Contains(".checkAction(", source, StringComparison.Ordinal);
        Assert.Contains("JunimoNoteMenu", source, StringComparison.Ordinal);
        Assert.Contains("seenJunimoNote", source, StringComparison.Ordinal);
        Assert.Contains("wizardJunimoNote", source, StringComparison.Ordinal);
        Assert.DoesNotContain("mailReceived.Add", source, StringComparison.Ordinal);
        Assert.DoesNotContain("mailForTomorrow.Add", source, StringComparison.Ordinal);
    }

    [Fact]
    public void FirstJunimoNoteReturnsControlOnlyAfterOwnedMenuExit()
    {
        var source = File.ReadAllText(FindRepositoryFile(
            "tools",
            "StardewAI.RuntimeTestHarness",
            "ModEntry.CommunityCenterFirstNote.cs"));
        var tick = source[source.IndexOf("private void TickCommunityCenterFirstNote()", StringComparison.Ordinal)
            ..source.IndexOf("private void CompleteCommunityCenterFirstNote(", StringComparison.Ordinal)];
        var exit = tick.IndexOf("if (active.ExitIssued)", StringComparison.Ordinal);
        var complete = tick.IndexOf("CompleteCommunityCenterFirstNote(active);", StringComparison.Ordinal);
        Assert.True(exit >= 0 && complete > exit);
        Assert.Contains("Game1.activeClickableMenu is null", tick[exit..complete], StringComparison.Ordinal);
        Assert.Contains("!active.CommunityCenter.bundleMutexes[1].IsLockHeld()", tick[exit..complete], StringComparison.Ordinal);
        Assert.Contains("ReferenceEquals(menu, active.NoteMenu)", tick, StringComparison.Ordinal);
        Assert.Contains("menu.readyToClose()", tick, StringComparison.Ordinal);
        Assert.Contains("menu.exitThisMenu();", tick, StringComparison.Ordinal);
        Assert.DoesNotContain("Game1.activeClickableMenu = ", source, StringComparison.Ordinal);
    }

    [Fact]
    public void LifecycleFixtureStartsLockedRuntimeEventsWithoutCompletingThem()
    {
        var source = File.ReadAllText(FindRepositoryFile(
            "tools",
            "StardewAI.RuntimeTestHarness",
            "ModEntry.CommunityCenterLifecycleFixture.cs"));

        Assert.Contains("Data\\\\Events\\\\Town", source, StringComparison.Ordinal);
        Assert.Contains("Data\\\\Events\\\\WizardHouse", source, StringComparison.Ordinal);
        Assert.Contains("611439/j 4/t 800 1300/w sunny/a 0 54/H", source, StringComparison.Ordinal);
        Assert.Contains("112/n seenJunimoNote", source, StringComparison.Ordinal);
        Assert.Contains("191393/Hn ccFishTank", source, StringComparison.Ordinal);
        Assert.Contains("location.checkForEvents()", source, StringComparison.Ordinal);
        Assert.Contains("spec.AssetName", source, StringComparison.Ordinal);
        Assert.Contains(
            "Game1.drawObjectDialogue",
            source,
            StringComparison.Ordinal);
        Assert.Contains(
            "holdCommunityCenterLifecycleEventForExecution = true",
            source,
            StringComparison.Ordinal);
        Assert.DoesNotContain("skipEvent", source, StringComparison.Ordinal);
        Assert.DoesNotContain("eventsSeen.Add", source, StringComparison.Ordinal);
        Assert.DoesNotContain("mailReceived.Add(\"ccDoorUnlock\")", source, StringComparison.Ordinal);
        Assert.DoesNotContain("mailReceived.Add(\"canReadJunimoText\")", source, StringComparison.Ordinal);
    }

    [Fact]
    public void LifecycleSmokeUsesIsolatedSaveAndAllFiveAdmissions()
    {
        var source = File.ReadAllText(FindRepositoryFile(
            "scripts",
            "Invoke-RuntimeCommunityCenterLifecycleSmoke.ps1"));

        Assert.Contains("Copy-Item -LiteralPath $sourceSavePath", source, StringComparison.Ordinal);
        Assert.Contains("$isolatedSavesPath", source, StringComparison.Ordinal);
        Assert.Contains("build-community-center-lifecycle-receipt", source, StringComparison.Ordinal);
        Assert.Contains("--emit-queue-execution-receipt", source, StringComparison.Ordinal);
        Assert.Contains("initial_unlock_event", source, StringComparison.Ordinal);
        Assert.Contains("first_junimo_note_interaction", source, StringComparison.Ordinal);
        Assert.Contains("junimo_text_unlock_event", source, StringComparison.Ordinal);
        Assert.Contains("room_mail_day_settlement", source, StringComparison.Ordinal);
        Assert.Contains("final_ceremony_event", source, StringComparison.Ordinal);
        Assert.Contains("05a-post-sleep-story-event", source, StringComparison.Ordinal);
        Assert.Contains("06a-final-ceremony-to-decision", source, StringComparison.Ordinal);
        Assert.Contains("advance_story_event_choice", source, StringComparison.Ordinal);
        Assert.Contains("dialogue_responses", source, StringComparison.Ordinal);
        Assert.Contains(
            "native_interstitial_not_lifecycle_transition",
            source,
            StringComparison.Ordinal);
        Assert.Contains("expected_lifecycle_transition_count = 5", source, StringComparison.Ordinal);

        var loopOptions = File.ReadAllText(FindRepositoryFile(
            "tools",
            "StardewAI.LiveTrainingLoop",
            "LiveTrainingOptions.cs"));
        var loopExecution = File.ReadAllText(FindRepositoryFile(
            "tools",
            "StardewAI.LiveTrainingLoop",
            "Program.RuntimeExecution.cs"));
        Assert.Contains("EmitQueueExecutionReceipt", loopOptions, StringComparison.Ordinal);
        Assert.Contains(
            "options.EmitQueueExecutionReceipt",
            loopExecution,
            StringComparison.Ordinal);
        Assert.Contains("queue_execution_receipt.v1", loopExecution, StringComparison.Ordinal);
    }

    [Fact]
    public void SleepHandsOffAConfirmedNewDayStoryEventToTheStoryExecutor()
    {
        var entry = File.ReadAllText(FindRepositoryFile(
            "tools", "StardewAI.RuntimeTestHarness", "ModEntry.cs"));
        var source = File.ReadAllText(FindRepositoryFile(
            "tools", "StardewAI.RuntimeTestHarness", "ModEntry.Sleep.cs"));
        var handoffStart = source.IndexOf(
            "private static bool IsPostSleepStoryEventHandoff",
            StringComparison.Ordinal);
        var handoffEnd = source.IndexOf(
            "private bool TrySettlePostSleepReceipts",
            handoffStart,
            StringComparison.Ordinal);
        Assert.True(handoffStart >= 0 && handoffEnd > handoffStart);
        var handoff = source[handoffStart..handoffEnd];

        Assert.Contains("Game1.CurrentEvent is not null", handoff, StringComparison.Ordinal);
        Assert.Contains("Game1.eventUp", handoff, StringComparison.Ordinal);
        Assert.Contains("!dialogue.isQuestion", handoff, StringComparison.Ordinal);
        Assert.DoesNotContain("TryApplySmapi", handoff, StringComparison.Ordinal);
        Assert.DoesNotContain("skipEvent", handoff, StringComparison.Ordinal);
        Assert.Contains("!sleep.SawNativeSaveCommit", source, StringComparison.Ordinal);
        Assert.Contains(
            "native_save_not_completed_before_story_event_handoff",
            source,
            StringComparison.Ordinal);
        Assert.Contains("post_sleep_story_event_handoff", source, StringComparison.Ordinal);
        Assert.Contains(
            "helper.Events.GameLoop.Saved += OnNativeSaveCommitted",
            entry,
            StringComparison.Ordinal);
        Assert.Contains(
            "private void OnNativeSaveCommitted",
            source,
            StringComparison.Ordinal);
        Assert.Contains("sleep.SawNativeSaveCommit = true", source, StringComparison.Ordinal);

        var admission = File.ReadAllText(FindRepositoryFile(
            "experiments",
            "StardewAI.GoalConditionedBootstrap",
            "QueueExecutionReceiptValidator.cs"));
        Assert.Contains("ReceiptPrimitiveIdentityMatches", admission, StringComparison.Ordinal);
        Assert.Contains("HasExactStepTypes", admission, StringComparison.Ordinal);
        Assert.Contains("\"executor.sleep\" when HasExactStepTypes", admission, StringComparison.Ordinal);
        Assert.Contains("\"sleep\"", admission, StringComparison.Ordinal);
    }

    [Fact]
    public void ExactBundleDonationFlowsThroughCandidatePlanAndActionQueue()
    {
        var snapshot = Snapshot(completedBefore: 1);
        var availability = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, new[] { "community_center.donate_bundle_items" }, true);
        var candidate = Assert.Single(Assert.Single(availability.Options).EventCandidates);

        Assert.True(candidate.Available, string.Join(";", candidate.BlockReasons));
        Assert.Equal("donate_community_center_item", candidate.Kind);
        Assert.Equal("(O)24", candidate.QualifiedItemId);
        AssertParameter(candidate.Parameters, "bundle_id", "0");
        AssertParameter(candidate.Parameters, "bundle_ingredient_index", "1");
        AssertParameter(candidate.Parameters, "required_stack", "1");
        AssertParameter(candidate.Parameters, "community_center_note_tile_x", "10");
        AssertParameter(candidate.Parameters, "interaction_tile_x", "10");
        AssertParameter(candidate.Parameters, "expected_bundle_reward_available_after", "false");
        AssertParameter(candidate.Parameters, "expected_area_complete_after", "false");

        var plan = new DailyPlanCompiler().Compile(
            new EventCandidateRanker().Rank(new BaselineTrainingReport(), availability),
            snapshot.StateHash);
        var step = Assert.Single(plan.Steps);
        Assert.Equal("donate_community_center_item", step.Kind);
        Assert.Contains("native_CommunityCenter_checkBundle_only", step.SafetyConstraints);
        Assert.Contains("no_direct_bundle_inventory_reward_mail_or_route_mutation", step.SafetyConstraints);

        var queue = new ActionQueueCompiler().Compile(plan, snapshot);
        var item = Assert.Single(queue.Items);
        Assert.Equal("pending", queue.Status);
        Assert.Equal("executor.donate_community_center_item", item.OptionId);
        Assert.Empty(item.BlockingReasons);
        Assert.Equal("donate_community_center_item", Assert.Single(item.NormalizedCommand.Steps).StepType);
    }

    [Fact]
    public void CompilerRejectsBundleDonationWhenCompletionProjectionDrifts()
    {
        var original = Snapshot(completedBefore: 1);
        var availability = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(original, new[] { "community_center.donate_bundle_items" }, true);
        var plan = new DailyPlanCompiler().Compile(
            new EventCandidateRanker().Rank(new BaselineTrainingReport(), availability),
            original.StateHash);
        var drifted = Snapshot(completedBefore: 2);
        plan.StateHash = drifted.StateHash;

        var queue = new ActionQueueCompiler().Compile(plan, drifted);

        Assert.Equal("blocked", queue.Status);
        Assert.Contains("community_center_donation_projection_drifted", Assert.Single(queue.Items).BlockingReasons);
    }

    [Fact]
    public void RemoteDonationUsesOneFreshConnectorAndLocksExactBundleIngredient()
    {
        var snapshot = RemoteSnapshot(Snapshot(completedBefore: 1));
        var availability = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, new[] { "community_center.donate_bundle_items" }, true);
        var candidate = Assert.Single(Assert.Single(availability.Options).EventCandidates);

        Assert.True(candidate.Available, string.Join(";", candidate.BlockReasons));
        Assert.Equal("route_connector_tile", candidate.Kind);
        Assert.Equal("Town", candidate.LocationId);
        Assert.Equal("(O)24", candidate.QualifiedItemId);
        AssertParameter(candidate.Parameters, "continuation.option_id", "community_center.donate_bundle_items");
        AssertParameter(candidate.Parameters, "continuation.bundle_data_key", "Pantry/0");
        AssertParameter(candidate.Parameters, "continuation.bundle_ingredient_index", "1");
        AssertParameter(candidate.Parameters, "continuation.qualified_item_id", "(O)24");
        AssertParameter(candidate.Parameters, "continuation.expected_item_quality", "0");
        AssertParameter(candidate.Parameters, "continuation.required_stack", "1");

        var plan = new DailyPlanCompiler().Compile(
            new EventCandidateRanker().Rank(new BaselineTrainingReport(), availability),
            snapshot.StateHash);
        var queue = new ActionQueueCompiler().Compile(plan, snapshot);
        var routeItem = Assert.Single(queue.Items);
        Assert.Equal("executor.traverse_connector", routeItem.OptionId);

    }

    [Theory]
    [InlineData(3, false)]
    [InlineData(4, true)]
    public void RemoteVaultNeedsFourNativeBundlesBeforeTravelling(int completed, bool unlocked)
    {
        var snapshot = RemoteSnapshot(CommunityCenterVaultPaymentMainlineTests.Snapshot(), completed);
        var availability = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, new[] { "community_center.donate_bundle_items" }, true);
        var candidate = Assert.Single(Assert.Single(availability.Options).EventCandidates);
        Assert.Equal("community-center-pay-vault-route:23:Town", candidate.CandidateId);
        Assert.Equal(unlocked, candidate.Available);
        if (!unlocked)
        {
            Assert.False(candidate.AllowedNow);
            Assert.Contains("community_center_area_note_locked", candidate.BlockReasons);
        }

        var ranking = new EventCandidateRanker().Rank(new BaselineTrainingReport(), availability);
        var plan = new DailyPlanCompiler().Compile(ranking, snapshot.StateHash);
        Assert.Equal(unlocked, plan.Steps.Any());
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    public void RemotePantryUsesUnlockedAreaNotLoadedMapTiles(int completed, bool unlocked)
    {
        var snapshot = RemoteSnapshot(Snapshot(completedBefore: 1), completed);
        var availability = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, new[] { "community_center.donate_bundle_items" }, true);
        var candidate = Assert.Single(Assert.Single(availability.Options).EventCandidates);
        Assert.Equal(unlocked, candidate.Available);
        if (!unlocked)
            Assert.Contains("community_center_area_note_locked", candidate.BlockReasons);
    }

    [Fact]
    public void RemoteVaultUsesAllNativeBitsRatherThanCompletedSlotSummary()
    {
        var snapshot = RemoteSnapshot(CommunityCenterVaultPaymentMainlineTests.Snapshot(), 4);
        var root = JsonSerializer.SerializeToNode(snapshot.State, JsonOptions)!.AsObject();
        root["world_progress"]!["community_center"]!["value"]!["bundles"]!["7"]![2] = false;
        var availability = new CandidateOptionAvailabilityEvaluator()
            .Evaluate(Envelope(snapshot, root), new[] { "community_center.donate_bundle_items" }, true);
        var candidate = Assert.Single(Assert.Single(availability.Options).EventCandidates);
        Assert.False(candidate.Available);
        Assert.Contains("community_center_area_note_locked", candidate.BlockReasons);
    }

    [Fact]
    public void FirstCraftsRoomNoteCanBeApproachedBeforeMapLoadsButNeedsALiveNoteOnSite()
    {
        var remote = RemoteSnapshot(FirstNoteSnapshot(), 0);
        var evaluator = new CandidateOptionAvailabilityEvaluator();
        var options = new[] { "community_center.donate_bundle_items" };
        var route = Assert.Single(Assert.Single(evaluator.Evaluate(remote, options, true).Options).EventCandidates);
        Assert.True(route.Available, string.Join(";", route.BlockReasons));
        Assert.Equal("route_connector_tile", route.Kind);

        var local = FirstNoteSnapshot();
        var root = JsonSerializer.SerializeToNode(local.State, JsonOptions)!.AsObject();
        root["world_progress"]!["community_center"]!["value"]!["bundle_rows"]![0]!["note_appears"] = false;
        var candidate = Assert.Single(Assert.Single(evaluator.Evaluate(Envelope(local, root), options, true).Options).EventCandidates);
        Assert.False(candidate.Available);
        Assert.Contains("community_center_first_note_projection_not_ready", candidate.BlockReasons);
    }

    internal static SnapshotEnvelope Snapshot(int completedBefore)
    {
        var completedAfter = completedBefore + 1;
        var json = $$$"""
        {
          "player": {
            "location_id":{"value":"CommunityCenter","status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "tile_x":{"value":8,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "tile_y":{"value":10,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "inventory":{"value":[{"slot_index":0,"qualified_item_id":"(O)24","stack":3}],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "world_progress": {
            "community_center":{"value":{
              "route_state":"undecided",
              "community_center_is_current_location":true,
              "can_read_junimo_text":true,
              "bundle_data_row_count":1,
              "projected_bundle_row_count":1,
              "unavailable_bundle_row_count":0,
              "complete_bundle_count":0,
              "areas_complete":[false,false,false,false,false,false],
              "bundle_rows":[{
                "projection_status":"exact",
                "projection_failure":"",
                "bundle_data_key":"Pantry/0",
                "bundle_id":0,
                "area_id":0,
                "area_name":"Pantry",
                "required_slot_count":4,
                "completed_ingredient_count":{{{completedBefore}}},
                "complete":false,
                "note_appears":true,
                "note_tile_x":10,
                "note_tile_y":10,
                "interaction_tile_x":10,
                "interaction_tile_y":10,
                "area_mutex_locked":false,
                "reward_available":false,
                "area_complete":false,
                "area_completion_mail_id":"ccPantry",
                "area_completion_mail_pending":false,
                "bulletin_thank_you_pending":false,
                "ingredients":[
                  {"ingredient_index":0,"item_id_or_category":"16","required_stack":1,"minimum_quality":0,"completed":true},
                  {"ingredient_index":1,"item_id_or_category":"24","required_stack":1,"minimum_quality":0,"completed":false},
                  {"ingredient_index":2,"item_id_or_category":"188","required_stack":1,"minimum_quality":0,"completed":false},
                  {"ingredient_index":3,"item_id_or_category":"190","required_stack":1,"minimum_quality":0,"completed":false},
                  {"ingredient_index":4,"item_id_or_category":"192","required_stack":1,"minimum_quality":0,"completed":false},
                  {"ingredient_index":5,"item_id_or_category":"250","required_stack":1,"minimum_quality":0,"completed":false}
                ],
                "donation_candidates":[{
                  "inventory_slot_index":0,
                  "ingredient_index":1,
                  "item_id":"24",
                  "qualified_item_id":"(O)24",
                  "runtime_type":"StardewValley.Object",
                  "quality":0,
                  "stack_before":3,
                  "stack_after":2,
                  "required_stack":1,
                  "inventory_item_total_before":3,
                  "inventory_item_total_after":2,
                  "completed_ingredient_count_before":{{{completedBefore}}},
                  "completed_ingredient_count_after":{{{completedAfter}}},
                  "completes_bundle":false,
                  "expected_bundle_reward_available_after":false,
                  "expected_complete_bundle_count_after":0,
                  "completes_area":false,
                  "expected_area_complete_after":false,
                  "expected_area_completion_mail_pending_after":false,
                  "expected_bulletin_thank_you_pending_after":false,
                  "expected_all_areas_complete_after":false,
                  "newly_appearing_note_area_ids":[],
                  "action_status":"ready"
                }]
              }]
            },"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "locations": {
            "collision_grid":{"value":{"location_id":"CommunityCenter","width":64,"height":64,"notable_tiles":[]},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "menus": {
            "active_menu":{"value":{"is_open":false,"type":"none"},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          }
        }
        """;
        var state = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json, JsonOptions)!;
        return new SnapshotEnvelope
        {
            StateHash = SnapshotHash.ComputeStateHash(state),
            GameTick = 1,
            RealTimestamp = "2026-07-18T00:00:00Z",
            Completeness = "complete",
            State = state
        };
    }

    private static SnapshotEnvelope FirstNoteSnapshot()
    {
        const string json = """
        {
          "player": {
            "location_id":{"value":"CommunityCenter","status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "tile_x":{"value":8,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "tile_y":{"value":10,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "inventory":{"value":[],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "world_progress": {
            "community_center":{"value":{
              "lifecycle":{
                "projection_status":"complete_locked_base_1.6.15",
                "stage":"first_junimo_note_pending",
                "door_unlock_received":true,
                "first_junimo_note_seen":false
              },
              "route_state":"undecided",
              "community_center_is_current_location":true,
              "can_read_junimo_text":false,
              "bundle_data_row_count":1,
              "projected_bundle_row_count":1,
              "unavailable_bundle_row_count":0,
              "complete_bundle_count":0,
              "areas_complete":[false,false,false,false,false,false],
              "bundle_rows":[{
                "projection_status":"exact",
                "projection_failure":"",
                "bundle_data_key":"Crafts Room/13",
                "bundle_id":13,
                "area_id":1,
                "area_name":"Crafts Room",
                "required_slot_count":4,
                "completed_ingredient_count":0,
                "complete":false,
                "note_appears":true,
                "note_tile_x":10,
                "note_tile_y":10,
                "interaction_tile_x":10,
                "interaction_tile_y":10,
                "area_mutex_locked":false,
                "reward_available":false,
                "area_complete":false,
                "area_completion_mail_id":"ccCraftsRoom",
                "area_completion_mail_pending":false,
                "bulletin_thank_you_pending":false,
                "ingredients":[],
                "donation_candidates":[]
              }]
            },"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "locations": {
            "collision_grid":{"value":{"location_id":"CommunityCenter","width":64,"height":64,"notable_tiles":[]},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "route_action_branch_coverage":{"value":{"rows":[]},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "menus": {
            "active_menu":{"value":{"is_open":false,"type":"none"},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          }
        }
        """;
        var state = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(
            json,
            JsonOptions)!;
        return new SnapshotEnvelope
        {
            StateHash = SnapshotHash.ComputeStateHash(state),
            GameTick = 1,
            RealTimestamp = "2026-09-24T00:00:00Z",
            Completeness = "complete",
            State = state
        };
    }

    internal static SnapshotEnvelope RemoteSnapshot(SnapshotEnvelope snapshot, int? completed = null)
    {
        var root = JsonSerializer.SerializeToNode(snapshot.State, JsonOptions)!.AsObject();
        root["player"]!["location_id"]!["value"] = "Town";
        root["player"]!["tile_x"]!["value"] = 9;
        root["player"]!["tile_y"]!["value"] = 10;
        root["player"]!.AsObject()["energy"] = FieldNode(270);
        root["time"] = new JsonObject { ["time"] = FieldNode(900) };
        var progress = root["world_progress"]!["community_center"]!["value"]!;
        progress["community_center_is_current_location"] = false;
        var rows = progress["bundle_rows"]!.AsArray();
        var row = rows[0]!;
        var action = row["money_payment"] ?? row["donation_candidates"]!.AsArray().FirstOrDefault();
        if (action is not null)
            action["action_status"] = "community_center_not_current_location";
        if (completed is int count)
        {
            row["note_appears"] = false;
            var bits = new JsonObject { [row["bundle_id"]!.ToString()] = new JsonArray(false, false, false) };
            for (var i = 0; i < count; i++)
            {
                var id = 7 + i;
                bits[id.ToString()] = new JsonArray(true, true, true);
                rows.Add(new JsonObject
                {
                    ["bundle_id"] = id, ["area_id"] = 2, ["projection_status"] = "exact", ["complete"] = true
                });
            }
            progress["bundles"] = bits;
            progress["complete_bundle_count"] = count;
            progress["bundle_data_row_count"] = rows.Count;
            progress["projected_bundle_row_count"] = rows.Count;
            if (action is not null)
                action["expected_complete_bundle_count_after"] = count + (action["completes_bundle"]!.GetValue<bool>() ? 1 : 0);
        }
        var locations = root["locations"]!.AsObject();
        locations["collision_grid"]!["value"]!["location_id"] = "Town";
        locations["route_graph"] = FieldNode(new
        {
            status = "complete",
            edges = new[]
            {
                new
                {
                    kind = "action_warp", from_location = "Town", from_x = 10, from_y = 10,
                    target_location = "CommunityCenter", target_x = 32, target_y = 23,
                    resolved = true
                }
            }
        });
        locations["route_connectors"] = FieldNode(new
        {
            location_id = "Town",
            connectors = new[]
            {
                new
                {
                    kind = "action_warp", tile_x = 10, tile_y = 10,
                    target_location = "CommunityCenter", target_x = 32, target_y = 23,
                    source_property = "Buildings.Action", action = "WarpCommunityCenter",
                    resolved = true
                }
            }
        });
        locations["route_gate_context"] = FieldNode(new
        {
            location_id = "Town",
            action_gates = new[]
            {
                new { tile_x = 10, tile_y = 10, allowed_now = true }
            }
        });
        locations["route_action_branch_coverage"] = FieldNode(new { rows = Array.Empty<object>() });
        return Envelope(snapshot, root);
    }

    private static SnapshotEnvelope Envelope(SnapshotEnvelope snapshot, JsonObject root)
    {
        var state = root.Deserialize<Dictionary<string, JsonElement>>(JsonOptions)!;
        return new SnapshotEnvelope
        {
            StateHash = SnapshotHash.ComputeStateHash(state), GameTick = snapshot.GameTick,
            RealTimestamp = snapshot.RealTimestamp, Completeness = snapshot.Completeness, State = state
        };
    }

    private static JsonNode FieldNode(object value) => JsonSerializer.SerializeToNode(new
    {
        value,
        status = "available",
        source = new { kind = "game_object", path = "test" },
        adapter = "test",
        read_at_tick = 1,
        confidence = 1
    }, JsonOptions)!;

    [Fact]
    public void RuntimeUsesOnlyNativeJunimoNoteLifecycleForProgressMutation()
    {
        var source = File.ReadAllText(FindRepositoryFile(
            "tools", "StardewAI.RuntimeTestHarness", "ModEntry.CommunityCenter.cs"));

        Assert.Contains("CommunityCenter.checkBundle", source, StringComparison.Ordinal);
        Assert.Contains("JunimoNoteMenu", source, StringComparison.Ordinal);
        Assert.Contains("menu.receiveLeftClick", source, StringComparison.Ordinal);
        Assert.Contains("menu.exitThisMenu", source, StringComparison.Ordinal);
        Assert.Contains("GetBundleIngredientDescriptionIndexForItem", source, StringComparison.Ordinal);
        Assert.Contains("CommunityCenterInteractionTileRuntime", source, StringComparison.Ordinal);
        Assert.Contains("HasPendingCommunityCenterMail", source, StringComparison.Ordinal);
        Assert.Contains("community_center_donation_outcome_projection_drifted", source, StringComparison.Ordinal);
        Assert.DoesNotContain("bundles.FieldDict", source, StringComparison.Ordinal);
        Assert.DoesNotContain("ConsumeStack", source, StringComparison.Ordinal);
        Assert.DoesNotContain("mailReceived.Add", source, StringComparison.Ordinal);
    }

    [Fact]
    public void CommunityCenterRouteUsesTheNativeHardcodedDoorContractEndToEnd()
    {
        var bridgeContract = File.ReadAllText(FindRepositoryFile(
            "src", "StardewAI.TransparentBridge", "Adapters", "ShopAccessReadAdapter.CommunityCenterWarp.cs"));
        var routeGraph = File.ReadAllText(FindRepositoryFile(
            "src", "StardewAI.TransparentBridge", "Adapters", "ShopAccessReadAdapter.RouteGraph.cs"));
        var connectors = File.ReadAllText(FindRepositoryFile(
            "src", "StardewAI.TransparentBridge", "Adapters", "ShopAccessReadAdapter.Connectors.cs"));
        var gates = File.ReadAllText(FindRepositoryFile(
            "src", "StardewAI.TransparentBridge", "Adapters", "ShopAccessReadAdapter.GatesBlockers.cs"));
        var runtime = File.ReadAllText(FindRepositoryFile(
            "tools", "StardewAI.RuntimeTestHarness", "ModEntry.MovementSleep.ResultsConnector.cs"));

        Assert.Contains("WarpCommunityCenter", bridgeContract, StringComparison.Ordinal);
        Assert.Contains("CommunityCenterWarpTargetLocation = \"CommunityCenter\"", bridgeContract, StringComparison.Ordinal);
        Assert.Contains("CommunityCenterWarpTargetX = 32", bridgeContract, StringComparison.Ordinal);
        Assert.Contains("CommunityCenterWarpTargetY = 23", bridgeContract, StringComparison.Ordinal);
        Assert.Contains("Game1.MasterPlayer?.mailReceived.Contains(\"ccDoorUnlock\")", bridgeContract, StringComparison.Ordinal);
        Assert.Contains("Game1.MasterPlayer?.mailReceived.Contains(\"JojaMember\")", bridgeContract, StringComparison.Ordinal);
        Assert.Contains("IsCommunityCenterWarpAction(parts[0])", routeGraph, StringComparison.Ordinal);
        Assert.Contains("IsCommunityCenterWarpAction(parts[0])", connectors, StringComparison.Ordinal);
        Assert.Contains("IsCommunityCenterWarpAction(parts[0])", gates, StringComparison.Ordinal);
        Assert.Contains("WarpCommunityCenter", runtime, StringComparison.Ordinal);
    }

    private static void AssertParameter(
        StardewAI.Contracts.Execution.SmallModelActionParameter[] parameters,
        string name,
        string value)
    {
        Assert.Contains(parameters, parameter => parameter.Name == name && parameter.Value == value);
    }

    private static string FindRepositoryFile(params string[] parts)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(new[] { directory.FullName }.Concat(parts).ToArray());
            if (File.Exists(candidate))
            {
                return candidate;
            }
            directory = directory.Parent;
        }
        throw new FileNotFoundException("Repository file not found.", Path.Combine(parts));
    }

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
}
