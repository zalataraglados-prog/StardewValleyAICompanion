using System.Text.Json;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;
using StardewAI.RuntimeTestHarness;

namespace StardewAI.Core.Tests;

public sealed partial class ForgeMainlineTests
{
    [Fact]
    public void ForgeCommitRequiresTheSameNativeFeeAndInventoryIndexAtBothBoundaries()
    {
        const string order = """[{"slot_index":2,"stack":10},{"slot_index":3,"stack":1}]""";
        const string reversed = """[{"slot_index":3,"stack":1},{"slot_index":2,"stack":10}]""";
        var request = new TrainingExecutionRequest
        {
            ForgeOperation = "gem_forge", ForgeShardCost = 10, ForgeShardCountBefore = 11,
            TimesEnchantedBefore = 7, ForgeShardStacksJson = order
        };
        Assert.True(NativeForgePayment.Matches(request, 10, 11, 7, order, order));
        Assert.False(NativeForgePayment.Matches(request, 10, 11, 7, order, reversed));
        Assert.False(NativeForgePayment.Matches(request, 10, 11, 7, reversed, reversed));
        Assert.False(NativeForgePayment.Matches(request, 10, 10, 7, order, order));
        Assert.False(NativeForgePayment.Matches(request, 10, 12, 7, order, order));
        Assert.False(NativeForgePayment.Matches(request, 10, 11, 8, order, order));
        Assert.False(NativeForgePayment.Matches(request, 15, 11, 7, order, order));

        request.ForgeShardStacksJson = null;
        Assert.True(NativeForgePayment.Matches(request, 10, 11, 7, order, order));
        Assert.False(NativeForgePayment.Matches(request, 10, 11, 7, order, reversed));
    }

    [Theory]
    [InlineData("unforge_weapon")]
    [InlineData("unforge_combined_ring")]
    public void RefundDoesNotNeedASpendingOrder(string operation)
    {
        var request = new TrainingExecutionRequest
        {
            ForgeOperation = operation, ForgeShardCost = 0, ForgeShardCountBefore = 0, TimesEnchantedBefore = 0
        };
        Assert.True(NativeForgePayment.Matches(request, 0, 0, 0, null, null));
        Assert.False(NativeForgePayment.Matches(request, 0, 1, 0, null, null));
    }

    [Fact]
    public void ExactForgeIntentFlowsThroughOneNativeForgePrimitive()
    {
        var snapshot = Snapshot();
        var availability = new CandidateOptionAvailabilityEvaluator().Evaluate(snapshot, new[] { Intent() }, true);
        var candidate = Assert.Single(Assert.Single(availability.Options).EventCandidates);
        Assert.True(candidate.Available, string.Join(";", candidate.BlockReasons));
        Assert.Equal("forge_item", candidate.Kind);
        Assert.Contains(candidate.Parameters, value => value.Name == "forge_source_id" && value.Value == "mini-forge:Farm:10,10");

        var ranked = new EventCandidateRanker().Rank(new(), availability);
        var plan = new DailyPlanCompiler().Compile(ranked, snapshot.StateHash);
        var step = Assert.Single(plan.Steps);
        Assert.Equal("forge_item", step.Kind);
        Assert.Contains("native_ForgeMenu_clicks_only", step.SafetyConstraints);

        var item = Assert.Single(new ActionQueueCompiler().Compile(plan, snapshot).Items);
        Assert.Equal("executor.forge_item", item.OptionId);
        Assert.Empty(item.BlockingReasons);
        Assert.Equal("forge_item", Assert.Single(item.NormalizedCommand.Steps).StepType);
    }

    [Fact]
    public void MissingPurposeOrExactInputSelectionIsExcludedUpstream()
    {
        var evaluator = new CandidateOptionAvailabilityEvaluator();
        var noPurpose = Intent();
        noPurpose.Parameters = noPurpose.Parameters.Where(value => value.Name != "forge_reason").ToArray();
        var noRight = Intent();
        noRight.Parameters = noRight.Parameters.Where(value => value.Name != "right_source_id").ToArray();
        Assert.Empty(Assert.Single(evaluator.Evaluate(Snapshot(), new[] { noPurpose }, true).Options).EventCandidates);
        Assert.Empty(Assert.Single(evaluator.Evaluate(Snapshot(), new[] { noRight }, true).Options).EventCandidates);
    }

    [Fact]
    public void InputStateDriftBlocksCompiler()
    {
        var snapshot = Snapshot();
        var candidate = Assert.Single(Assert.Single(new CandidateOptionAvailabilityEvaluator().Evaluate(snapshot, new[] { Intent() }, true).Options).EventCandidates);
        var action = new SmallModelActionEnvelope
        {
            ModelOutputId = "forge-drift", SourceModel = "test", StateHash = snapshot.StateHash, GoalId = "test",
            ExecutionMode = "training_singleplayer",
            Actor = new ActionActorRef { ActorId = "training_farmer.test", ActorType = "training_farmer", ControlSurface = "training_sandbox" },
            Actions = new[] { new SmallModelAction { ActionId = "forge", OptionId = "executor.forge_item", Rationale = "test", Parameters = candidate.Parameters.Select(value => value.Name == "left_state_json" ? P(value.Name, "{}") : value).ToArray() } }
        };
        Assert.Contains("forge_item_projection_drifted", Assert.Single(new ActionQueueCompiler().Compile(action, snapshot).Items).BlockingReasons);
    }

    [Fact]
    public void RuntimeUsesNativeForgeMenuClicksWithoutDirectForgeMutation()
    {
        var source = File.ReadAllText(Path.Combine(FindRepositoryRoot(), "tools", "StardewAI.RuntimeTestHarness", "ModEntry.Forge.cs"));
        Assert.Contains("active.Location.checkAction", source, StringComparison.Ordinal);
        Assert.Contains("value.checkForAction(Game1.player)", source, StringComparison.Ordinal);
        Assert.Contains("menu.receiveLeftClick", source, StringComparison.Ordinal);
        Assert.DoesNotContain(".Forge(", source, StringComparison.Ordinal);
        Assert.DoesNotContain(".Combine(", source, StringComparison.Ordinal);
        Assert.DoesNotContain("ReduceId(", source, StringComparison.Ordinal);
    }

    [Fact]
    public void TypedRuntimeRequestRoundTripsForgeContract()
    {
        var request = new TrainingExecutionRequest
        {
            ForgeCandidateId = "candidate", ForgeOperation = "gem_forge", ForgeReason = "combat_upgrade",
            ForgeSourceId = "mini-forge:Farm:10,10", ForgeSourceKind = "mini_forge",
            LeftSourceId = "inventory:0", LeftStateJson = "{}", RightSourceId = "inventory:1", RightStateJson = "{}",
            ForgeShardCost = 10, ForgeShardRefund = 0, ForgeShardCountBefore = 20,
            TimesEnchantedBefore = 0, TimesEnchantedAfter = 0, ForgeOutputContractKind = "exact_item_state",
            ExpectedOutputStateJson = "{}", RandomOutcomeContractJson = ""
        };
        var json = JsonSerializer.Serialize(request, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var result = JsonSerializer.Deserialize<TrainingExecutionRequest>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Assert.Equal("gem_forge", result.ForgeOperation);
        Assert.Equal(10, result.ForgeShardCost);
        Assert.Equal("exact_item_state", result.ForgeOutputContractKind);
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "StardewValleyAICompanion.sln"))) return directory.FullName;
            directory = directory.Parent;
        }
        throw new DirectoryNotFoundException("Repository root not found.");
    }
}
