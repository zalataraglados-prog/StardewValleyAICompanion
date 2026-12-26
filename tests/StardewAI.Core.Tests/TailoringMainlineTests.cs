using System.Text.Json;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed partial class TailoringMainlineTests
{
    [Fact]
    public void ExactLiveTailoringCandidateFlowsThroughOneNativePrimitive()
    {
        var snapshot = Snapshot();
        var availability = new CandidateOptionAvailabilityEvaluator().Evaluate(snapshot, new[]
        {
            new OptionAvailabilityCandidate { OptionId = "tailoring.sew_item", ExplicitConfirmationGranted = true }
        }, true);
        var candidate = Assert.Single(Assert.Single(availability.Options).EventCandidates);
        Assert.True(candidate.Available, string.Join(";", candidate.BlockReasons));
        Assert.Equal("tailor_item", candidate.Kind);
        Assert.Contains(candidate.Parameters, value => value.Name == "tailoring_recipe_id" && value.Value == "BasicPullover_FromWood");

        var ranked = new EventCandidateRanker().Rank(new(), availability);
        var plan = new DailyPlanCompiler().Compile(ranked, snapshot.StateHash);
        var step = Assert.Single(plan.Steps);
        Assert.Equal("tailor_item", step.Kind);
        Assert.Contains("native_TailoringMenu_clicks_only", step.SafetyConstraints);

        var item = Assert.Single(new ActionQueueCompiler().Compile(plan, snapshot).Items);
        Assert.Equal("executor.tailor_item", item.OptionId);
        Assert.Empty(item.BlockingReasons);
        Assert.Equal("tailor_item", Assert.Single(item.NormalizedCommand.Steps).StepType);
    }

    [Fact]
    public void FreshCompilerRejectsInputOrOutputDomainDrift()
    {
        var snapshot = Snapshot();
        var candidate = Assert.Single(Assert.Single(new CandidateOptionAvailabilityEvaluator().Evaluate(snapshot, new[]
        {
            new OptionAvailabilityCandidate { OptionId = "tailoring.sew_item", ExplicitConfirmationGranted = true }
        }, true).Options).EventCandidates);
        var action = new SmallModelActionEnvelope
        {
            ModelOutputId = "tailoring-drift",
            SourceModel = "test",
            StateHash = snapshot.StateHash,
            GoalId = "test",
            ExecutionMode = "training_singleplayer",
            Actor = new ActionActorRef
            {
                ActorId = "training_farmer.test",
                ActorType = "training_farmer",
                ControlSurface = "training_sandbox"
            },
            Actions = new[]
            {
                new SmallModelAction
                {
                    ActionId = "tailor",
                    OptionId = "executor.tailor_item",
                    Rationale = "test",
                    Parameters = candidate.Parameters.Select(value => value.Name == "expected_output_state_json"
                        ? P(value.Name, "{}")
                        : value).ToArray()
                }
            }
        };
        Assert.Contains("tailoring_projection_drifted", Assert.Single(new ActionQueueCompiler().Compile(action, snapshot).Items).BlockingReasons);
    }

    [Fact]
    public void RuntimeUsesNativeMenuAndCollectsLeftoversWithoutDirectMutation()
    {
        var source = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(), "tools", "StardewAI.RuntimeTestHarness", "ModEntry.Tailoring.cs"));
        Assert.Contains("active.Location.checkAction", source, StringComparison.Ordinal);
        Assert.Contains("machine.checkForAction(Game1.player)", source, StringComparison.Ordinal);
        Assert.Contains("menu.receiveLeftClick", source, StringComparison.Ordinal);
        Assert.Contains("ReturnTailoringIngredient", source, StringComparison.Ordinal);
        Assert.DoesNotContain("applyStats(", source, StringComparison.Ordinal);
        Assert.DoesNotContain(".Dye(", source, StringComparison.Ordinal);
        Assert.DoesNotContain("MarkItemAsTailored(", source, StringComparison.Ordinal);
        Assert.DoesNotContain("Game1.random", source, StringComparison.Ordinal);
    }

    [Fact]
    public void BridgeUsesLiveRecipeDataAndExcludesDyeBranch()
    {
        var source = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(), "src", "StardewAI.TransparentBridge", "Adapters", "PlayerReadAdapter.Tailoring.cs"));
        Assert.Contains("DataLoader.TailoringRecipes(Game1.temporaryContent)", source, StringComparison.Ordinal);
        Assert.Contains("belongs_to_tailoring.dye_item", source, StringComparison.Ordinal);
        Assert.Contains("native_random_result_domain", source, StringComparison.Ordinal);
        Assert.Contains("(BC)247", source, StringComparison.Ordinal);
        Assert.Contains("eventsSeen.Contains(\"992559\")", source, StringComparison.Ordinal);
    }

    [Fact]
    public void TypedRuntimeRequestRoundTripsTailoringContract()
    {
        var request = new TrainingExecutionRequest
        {
            TailoringCandidateId = "candidate",
            TailoringOperation = "recipe",
            TailoringPurpose = "first_tailor_discovery",
            TailoringRecipeId = "BasicPullover_FromWood",
            TailoringSourceId = "sewing-machine:Farm:10,10",
            TailoringSourceKind = "placed_sewing_machine",
            LeftSourceId = "inventory:0",
            LeftStateJson = "{}",
            RightSourceId = "inventory:1",
            RightStateJson = "{}",
            TailoringSpendLeftCount = 1,
            TailoringSpendRightCount = 1,
            TailoringOutputContractKind = "exact_item_state",
            TailoringTailoredCountsBeforeJson = "{}",
            TailoringMarksTailoredItem = true,
            TailoringNativeContract = "native"
        };
        var json = JsonSerializer.Serialize(request, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var result = JsonSerializer.Deserialize<TrainingExecutionRequest>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Assert.Equal("BasicPullover_FromWood", result.TailoringRecipeId);
        Assert.Equal(1, result.TailoringSpendRightCount);
        Assert.True(result.TailoringMarksTailoredItem);
    }

    private static SmallModelActionParameter P(string name, string value) => new() { Name = name, Value = value };

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "StardewValleyAICompanion.sln")))
                return directory.FullName;
            directory = directory.Parent;
        }
        throw new DirectoryNotFoundException("Repository root not found.");
    }
}
