using System.Text.Json;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed partial class CookingMainlineTests
{
    [Fact]
    public void ExplicitRecipeFlowsThroughOneNativeCookingPrimitive()
    {
        var snapshot = Snapshot();
        var availability = new CandidateOptionAvailabilityEvaluator().Evaluate(
            snapshot,
            new[] { Intent() },
            includeExecutorCalibrationOptions: true);
        var candidate = Assert.Single(Assert.Single(availability.Options).EventCandidates);

        Assert.True(candidate.Available, string.Join(";", candidate.BlockReasons));
        Assert.Equal("cook_recipe", candidate.Kind);
        Assert.Contains(candidate.Parameters, row => row.Name == "cooking_source_id" && row.Value == "kitchen:FarmHouse:5,5");
        Assert.Contains(candidate.Parameters, row =>
            row.Name == "authoritative_route_sources_json" &&
            row.Value.Contains(
                "cooking_recipe:Fried Egg",
                StringComparison.Ordinal));

        var ranked = new EventCandidateRanker().Rank(new(), availability);
        var plan = new DailyPlanCompiler().Compile(ranked, snapshot.StateHash);
        var step = Assert.Single(plan.Steps);
        Assert.Equal("cook_recipe", step.Kind);
        Assert.Contains("native_CraftingPage_click_only", step.SafetyConstraints);

        var item = Assert.Single(new ActionQueueCompiler().Compile(plan, snapshot).Items);
        Assert.Equal("executor.cook_recipe", item.OptionId);
        Assert.Empty(item.BlockingReasons);
        Assert.Equal("cook_recipe", Assert.Single(item.NormalizedCommand.Steps).StepType);
    }

    [Fact]
    public void MissingPurposeOrUnsupportedMultiCraftIsExcludedUpstream()
    {
        var evaluator = new CandidateOptionAvailabilityEvaluator();
        var noPurpose = Intent();
        noPurpose.Parameters = noPurpose.Parameters.Where(row => row.Name != "cooking_reason").ToArray();
        var multi = Intent();
        multi.Parameters = multi.Parameters.Select(row => row.Name == "craft_count" ? P("craft_count", "2") : row).ToArray();

        Assert.Empty(Assert.Single(evaluator.Evaluate(Snapshot(), new[] { noPurpose }, true).Options).EventCandidates);
        Assert.Empty(Assert.Single(evaluator.Evaluate(Snapshot(), new[] { multi }, true).Options).EventCandidates);
    }

    [Fact]
    public void MaterialOrSeasoningDriftBlocksCompiler()
    {
        var snapshot = Snapshot();
        var availability = new CandidateOptionAvailabilityEvaluator().Evaluate(snapshot, new[] { Intent() }, true);
        var candidate = Assert.Single(Assert.Single(availability.Options).EventCandidates);
        var parameters = candidate.Parameters
            .Select(row => row.Name == "seasoning_rows_json" ? P(row.Name, "[]") : row)
            .ToArray();
        var action = new SmallModelActionEnvelope
        {
            ModelOutputId = "cooking-drift",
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
                    ActionId = "cook",
                    OptionId = "executor.cook_recipe",
                    Rationale = "test drift",
                    Parameters = parameters
                }
            }
        };

        Assert.Contains("cook_recipe_projection_drifted",
            Assert.Single(new ActionQueueCompiler().Compile(action, snapshot).Items).BlockingReasons);
    }

    [Fact]
    public void RuntimeUsesNativeKitchenAndCookoutEntryWithoutDirectMutation()
    {
        var source = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(), "tools", "StardewAI.RuntimeTestHarness", "ModEntry.Cooking.cs"));

        Assert.Contains("active.Location.checkAction", source, StringComparison.Ordinal);
        Assert.Contains("checkForAction(Game1.player)", source, StringComparison.Ordinal);
        Assert.Contains("TryClickCraftingRecipe", source, StringComparison.Ordinal);
        Assert.DoesNotContain("recipesCooked[", source, StringComparison.Ordinal);
        Assert.DoesNotContain("Game1.player.Items[", source, StringComparison.Ordinal);
        Assert.DoesNotContain("achievements.Add", source, StringComparison.Ordinal);
    }

    [Fact]
    public void TransparentCookingScanDoesNotForcePersistentHomeMapReloads()
    {
        var cooking = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(), "src", "StardewAI.TransparentBridge", "Adapters", "PlayerReadAdapter.Cooking.cs"));
        var forge = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(), "src", "StardewAI.TransparentBridge", "Adapters", "PlayerReadAdapter.Forge.cs"));
        var boards = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(), "src", "StardewAI.TransparentBridge", "Adapters", "ProgressReadAdapter.SpecialOrderBoards.cs"));
        var construction = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(), "src", "StardewAI.TransparentBridge", "Adapters", "PlayerReadAdapter.BuildingConstruction.cs"));
        var currentLocation = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(), "src", "StardewAI.TransparentBridge", "Adapters", "CurrentLocationReadAdapter.cs"));

        foreach (var source in new[] { cooking, forge, boards })
        {
            Assert.Contains("location.map?.GetLayer(\"Buildings\")", source, StringComparison.Ordinal);
            Assert.DoesNotContain("location.Map?.GetLayer(\"Buildings\")", source, StringComparison.Ordinal);
        }
        Assert.Contains("Where(IsLoadedBuildableLocation)", construction, StringComparison.Ordinal);
        Assert.Contains("var map = location.map;", construction, StringComparison.Ordinal);
        Assert.DoesNotContain("Where(location => location.IsBuildableLocation())", construction, StringComparison.Ordinal);
        Assert.Contains("ReadLoadedHomeEntry(home)", currentLocation, StringComparison.Ordinal);
        Assert.DoesNotContain("home.getEntryLocation()", currentLocation, StringComparison.Ordinal);
        Assert.DoesNotContain("home.GetPlayerBedSpot()", currentLocation, StringComparison.Ordinal);
    }

    [Fact]
    public void TypedRuntimeRequestRoundTripsCookingContract()
    {
        var request = new TrainingExecutionRequest
        {
            CraftCount = 1,
            CookingReason = "buff_supply",
            CookingSourceId = "kitchen:FarmHouse:5,5",
            CookingSourceKind = "kitchen",
            RecipesCookedBefore = 2,
            SeasoningRowsJson = "[]",
            MaterialContainerIdsJson = "[\"kitchen-fridge:FarmHouse\"]",
            ExpectedOutputOrderData = "QI_COOKING"
        };
        var json = JsonSerializer.Serialize(request, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var roundTrip = JsonSerializer.Deserialize<TrainingExecutionRequest>(json,
            new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

        Assert.Equal(1, roundTrip.CraftCount);
        Assert.Equal("buff_supply", roundTrip.CookingReason);
        Assert.Equal(2, roundTrip.RecipesCookedBefore);
        Assert.Equal("QI_COOKING", roundTrip.ExpectedOutputOrderData);
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "StardewValleyAICompanion.sln")))
            {
                return directory.FullName;
            }
            directory = directory.Parent;
        }
        throw new DirectoryNotFoundException("Repository root not found.");
    }
}
