using System.Text.Json;
using StardewAI.Contracts.Capabilities;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed class StarterGiftMainlineTests
{
    [Fact]
    public void StarterGiftIsFiveGateVerifiedAndTrainingEligible()
    {
        var declaration = OptionCapabilityRegistrySource.GetRequired("rewards.claim_starter_gift");

        Assert.Equal(CapabilityCompilerStatus.StepAndParameterCompilerDeclared, declaration.CompilerStatus);
        Assert.True(declaration.HarnessDispatchSupported);
        Assert.True(declaration.ProductExecutorSupported);
        Assert.True(declaration.AutonomousCandidateEnabled);
        Assert.True(TrainingEligibilityPolicy.IsEligible(declaration));
        Assert.Equal(new[] { "EVD-342" }, declaration.ReadEvidenceIds);
        Assert.Equal(new[] { "EVD-342" }, declaration.CandidateEvidenceIds);
        Assert.Equal(new[] { "EVD-342" }, declaration.CompilerEvidenceIds);
        Assert.Equal(new[] { "EVD-342" }, declaration.RuntimeEvidenceIds);
        Assert.Equal(new[] { "EVD-342" }, declaration.OutputEvidenceIds);
        Assert.Empty(declaration.TrainingExclusionReasons);
        Assert.Equal(
            ImplementationEngineIds.InventoryTransfer,
            OptionImplementationCatalog.GetRequired(declaration.OptionId).PrimaryEngineId);
    }

    [Fact]
    public void ReadyStarterGiftCompilesFromParameterlessIntent()
    {
        var snapshot = Snapshot("ready", true);
        var request = new SmallModelActionEnvelope
        {
            ModelOutputId = "starter-gift.intent",
            SourceModel = "test",
            StateHash = snapshot.StateHash,
            GoalId = "goal.grandpa_max_score_year3",
            ExecutionMode = "training_singleplayer",
            Actor = new ActionActorRef
            {
                ActorId = "training_farmer.main",
                ActorType = "training_farmer",
                ControlSurface = "training_sandbox"
            },
            Actions = new[]
            {
                new SmallModelAction
                {
                    ActionId = "claim.starter-gift",
                    OptionId = "rewards.claim_starter_gift",
                    Rationale = "unlock the fresh-save crop-production path"
                }
            }
        };

        var queue = new ActionQueueCompiler().Compile(request, snapshot);

        var item = Assert.Single(queue.Items);
        Assert.Equal("pending", queue.Status);
        Assert.Empty(item.BlockingReasons);
        Assert.Equal("claim_starter_gift", Assert.Single(item.NormalizedCommand.Steps).StepType);
        Assert.Contains(item.NormalizedCommand.Parameters, parameter => parameter.Name == "quest_id" && parameter.Value == "6");
        Assert.Contains(item.NormalizedCommand.Parameters, parameter => parameter.Name == "stand_tile_x" && parameter.Value == "3");
        Assert.Contains(item.NormalizedCommand.Parameters, parameter => parameter.Name == "stand_tile_y" && parameter.Value == "8");
    }

    [Fact]
    public void TransparentStarterGiftCandidateFlowsThroughDailyPlan()
    {
        var snapshot = Snapshot("ready", true);
        var availability = new CandidateOptionAvailabilityEvaluator().Evaluate(
            snapshot,
            new[] { "rewards.claim_starter_gift" },
            includeExecutorCalibrationOptions: true);
        var candidate = Assert.Single(availability.Options.Single().EventCandidates);

        Assert.True(candidate.Available, string.Join(";", candidate.BlockReasons));
        Assert.True(candidate.AllowedNow);
        Assert.True(candidate.AllowedToday);
        Assert.Equal("claim_starter_gift", candidate.Kind);
        Assert.Contains("fresh_snapshot_replan_required=true", candidate.ExpectedEffect);

        var ranked = new EventCandidateRanker().Rank(new BaselineTrainingReport(), availability);
        var plan = new DailyPlanCompiler().Compile(ranked, snapshot.StateHash);
        var step = Assert.Single(plan.Steps);

        Assert.Equal("claim_starter_gift", step.Kind);
        Assert.Contains("native_GameLocation.checkAction_only", step.SafetyConstraints);
        var queue = new ActionQueueCompiler().Compile(plan, snapshot);
        Assert.Equal("rewards.claim_starter_gift", Assert.Single(queue.Items).OptionId);
    }

    [Fact]
    public void MissingOrUnownedStarterGiftFailsClosed()
    {
        var snapshot = Snapshot("blocked_farmhouse_not_owned_by_current_player", false);
        var availability = new CandidateOptionAvailabilityEvaluator().Evaluate(
            snapshot,
            new[] { "rewards.claim_starter_gift" },
            includeExecutorCalibrationOptions: true);
        var candidate = Assert.Single(availability.Options.Single().EventCandidates);
        Assert.False(candidate.Available);
        Assert.Contains(candidate.BlockReasons, reason => reason.StartsWith("starter_gift_not_ready", StringComparison.Ordinal));

        var request = new SmallModelActionEnvelope
        {
            ModelOutputId = "starter-gift.blocked",
            SourceModel = "test",
            StateHash = snapshot.StateHash,
            GoalId = "goal.grandpa_max_score_year3",
            ExecutionMode = "training_singleplayer",
            Actor = new ActionActorRef { ActorId = "training_farmer.main", ActorType = "training_farmer", ControlSurface = "training_sandbox" },
            Actions = new[] { new SmallModelAction { ActionId = "claim.starter-gift", OptionId = "rewards.claim_starter_gift" } }
        };
        var queue = new ActionQueueCompiler().Compile(request, snapshot);
        Assert.Equal("blocked", queue.Status);
        Assert.Contains(queue.Items.Single().BlockingReasons, reason => reason.StartsWith("starter_gift_not_ready_by_transparent_state", StringComparison.Ordinal));
    }

    [Fact]
    public void GrandpaMoneyDirectionOwnsStarterGiftAsFreshSaveSupportingTransition()
    {
        var money = GrandpaDirectionCatalog.Entries.Single(entry => entry.DirectionId == "earn_money");
        Assert.Contains("rewards.claim_starter_gift", money.PermittedOptionIds);
        Assert.Contains("claim_starter_gift", money.PermittedCandidateKinds);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GiftStandRequiresRealApproachAndRechecksBeforeDispatch(bool fullDirection)
    {
        var clear = House();
        var detour = House((2, 6), (3, 5), (4, 6));
        var sealedOff = House((2, 6), (3, 5), (4, 6), (2, 7), (4, 7), (3, 8));
        var options = fullDirection
            ? GrandpaDirectionCatalog.Entries.Single(e => e.DirectionId == "earn_money").PermittedOptionIds
            : new[] { "rewards.claim_starter_gift" };
        var compiler = new ActionQueueCompiler();
        var guard = new ActionQueueDispatchReadinessService();
        var ledger = new StrategyCommitmentLedger();
        var (oldPlan, old) = Plan(clear, 2, 3, 6);
        var (_, updated) = Plan(detour, 6, 2, 7);
        Assert.True(guard.Evaluate(updated, updated.Items[0], ledger, detour.StateHash, detour).Ready);
        Assert.False(guard.Evaluate(old, old.Items[0], ledger, detour.StateHash, detour).Ready);
        oldPlan.StateHash = detour.StateHash;
        Assert.NotEqual("pending", compiler.Compile(oldPlan, detour).Status);
        var blocked = new CandidateOptionAvailabilityEvaluator().Evaluate(sealedOff, options, includeExecutorCalibrationOptions: false);
        Assert.DoesNotContain(blocked.Options.SelectMany(o => o.EventCandidates), c => c.Kind == "claim_starter_gift" && c.Available);

        (SmallModelPlanEnvelope, ActionQueueEnvelope) Plan(SnapshotEnvelope s, int distance, int x, int y)
        {
            var available = new CandidateOptionAvailabilityEvaluator().Evaluate(s, options, includeExecutorCalibrationOptions: false);
            var candidate = Assert.Single(available.Options.SelectMany(o => o.EventCandidates), c => c.Kind == "claim_starter_gift");
            Assert.True(candidate.Available, string.Join(";", candidate.BlockReasons));
            Assert.Equal(180 + distance * 60, candidate.EstimatedTicks);
            var ranked = new EventCandidateRanker().Rank(new BaselineTrainingReport(), available);
            var plan = new DailyPlanCompiler().Compile(ranked, s.StateHash, "goal.economy.earn_money");
            var queue = compiler.Compile(plan, s);
            Assert.Equal("pending", queue.Status);
            var item = Assert.Single(queue.Items);
            Assert.Equal("rewards.claim_starter_gift", item.OptionId);
            Assert.Contains(item.NormalizedCommand.Parameters, p => p.Name == "stand_tile_x" && p.Value == x.ToString());
            Assert.Contains(item.NormalizedCommand.Parameters, p => p.Name == "stand_tile_y" && p.Value == y.ToString());
            return (plan, queue);
        }
    }

    [Theory]
    [InlineData(64, true)]
    [InlineData(65, false)]
    public void ApproachUsesNativeMovementLimit(int distance, bool allowed)
    {
        var state = House(playerY: distance + 8, blocks: []);
        var result = new CandidateOptionAvailabilityEvaluator().Evaluate(state, ["rewards.claim_starter_gift"]);
        Assert.Equal(allowed, Assert.Single(result.Options.Single().EventCandidates).Available);
    }

    private static SnapshotEnvelope House(params (int x, int y)[] blocks) => House(4, blocks);

    private static SnapshotEnvelope House(int playerY, (int x, int y)[] blocks)
    {
        var state = JsonSerializer.SerializeToNode(Snapshot("ready", true).State)!.AsObject();
        state["player"]!["tile_x"]!["value"] = 3;
        state["player"]!["tile_y"]!["value"] = playerY;
        state["current_location"]!["starter_gift_claim"]!["value"]!["stand_tiles"] = JsonSerializer.SerializeToNode(
            new[] { (3, 6), (3, 8), (2, 7), (4, 7) }.Select(p => new { tile_x = p.Item1, tile_y = p.Item2, available = true }));
        var grid = new
        {
            width = 10, height = 80, location_id = "FarmHouse",
            notable_tiles = blocks.Append((3, 7)).Select(p => new { tile_x = p.Item1, tile_y = p.Item2, collision_blocked = true })
        };
        state["locations"] = JsonSerializer.SerializeToNode(new { collision_grid = new { status = "available", value = grid } });
        var fields = state.Deserialize<Dictionary<string, JsonElement>>()!;
        return new SnapshotEnvelope { State = fields, StateHash = SnapshotHash.ComputeStateHash(fields), GameTick = 1 };
    }

    private static SnapshotEnvelope Snapshot(string status, bool present)
    {
        const string outputJson = "[{\"runtimeType\":\"StardewValley.Object\",\"qualifiedItemId\":\"(O)472\",\"quality\":0,\"unitStateSha256\":\"starter-seed-state\",\"quantity\":15}]";
        var json = $$$"""
        {
          "player": {
            "location_id":{"value":"FarmHouse","status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "tile_x":{"value":9,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "tile_y":{"value":9,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "menus":{"active_menu":{"value":{"is_open":false,"type":"none"},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}},
          "current_location": {
            "objects":{"value":[],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "starter_gift_claim":{"value":{
              "status":"{{{status}}}","location_id":"FarmHouse","location_runtime_type":"StardewValley.Locations.FarmHouse",
              "is_farmhouse":true,"farmhouse_owned_by_current_player":{{{present.ToString().ToLowerInvariant()}}},
              "target_tile_x":3,"target_tile_y":7,"target_runtime_type":"StardewValley.Objects.Chest","qualified_item_id":"(BC)130",
              "exact_starter_gift_present":{{{present.ToString().ToLowerInvariant()}}},"content_slot_count":1,
              "expected_output_items_json":{{{JsonSerializer.Serialize(outputJson)}}},"inventory_accepts_all_outputs":true,
              "expected_quest_id":"6","expected_quest_present_before":false,"expected_quest_present_after":true,"farm_type":0,
              "stand_tiles":[{"tile_x":3,"tile_y":8,"on_map":true,"collision_blocked":false,"available":true}],
              "interaction_kind":"location_object","expected_action_type":"StarterGiftChest",
              "native_contract":"FarmHouse_owned_by_current_player->Chest.checkForAction_giftbox_starter->dumpContents_addQuest_and_addItemByMenuIfNecessaryElseHoldUp->remove_empty_giftbox",
              "projection_fingerprint":"starter-gift-test-fingerprint"
            },"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          }
        }
        """;
        var state = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json, JsonOptions)!;
        return new SnapshotEnvelope
        {
            StateHash = SnapshotHash.ComputeStateHash(state),
            GameTick = 1,
            RealTimestamp = "2026-10-24T00:00:00Z",
            Completeness = "complete",
            State = state
        };
    }

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
}
