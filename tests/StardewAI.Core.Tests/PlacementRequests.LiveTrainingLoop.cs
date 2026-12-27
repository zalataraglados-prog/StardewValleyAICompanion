using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Core.Tests;

internal static class LiveRequestFactory
{
    internal static readonly Func<LiveTrainingOptions, JsonObject, string, string, string, TrainingExecutionRequest> Build =
        typeof(LiveTrainingOptions).Assembly.GetType("Program")!
            .GetMethod("BuildExecutionRequest", BindingFlags.NonPublic | BindingFlags.Static)!
            .CreateDelegate<Func<LiveTrainingOptions, JsonObject, string, string, string, TrainingExecutionRequest>>();
}

public sealed class PlacementRequestTests
{
    [Theory]
    [InlineData(0, 450, true)]
    [InlineData(1, 100, true)]
    [InlineData(0, 450, false)]
    [InlineData(2, 0, false)]
    public void FarmhouseUpgradeRequestPreservesObservedMaterialOrder(int level, int quantity, bool known)
    {
        var s = MarriageHouseMainlineTests.Supply(level, level == 2 ? 0 : 3, quantity, known ? [5, 2] : null);
        var available = new CandidateOptionAvailabilityEvaluator().Evaluate(s, ["housing.advance_farmhouse"], false);
        var plan = new DailyPlanCompiler().Compile(new EventCandidateRanker().Rank(new(), available), s.StateHash);
        var queue = new ActionQueueCompiler().Compile(plan, s);
        Assert.Equal("pending", queue.Status);
        var item = Assert.Single(queue.Items);
        var request = LiveRequestFactory.Build(new(), JsonSerializer.SerializeToNode(item)!.AsObject(), s.StateHash,
            queue.QueueId, item.OptionId);
        Assert.Equal(quantity, request.RequiredStack);
        var order = JsonSerializer.SerializeToNode(request)!["farmhouse_upgrade_material_stacks_json"];
        if (!known)
            Assert.Null(order);
        else
            Assert.Equal(JsonSerializer.Serialize(new[] { new { slot_index = 5, stack = quantity },
                new { slot_index = 2, stack = 3 } }), order?.GetValue<string>());
    }


    [Fact]
    public void PlantGrassCarriesInventoryStack()
    {
        var s = GrassPlacementMainlineTests.Snapshot("297", "(O)297", 1);
        Check(s, GrassPlacementMainlineTests.Request(s, "297", "(O)297", 1), 2);
    }

    [Fact]
    public void FlooringCarriesInventoryStack()
    {
        var s = FlooringPlacementMainlineTests.Snapshot("328", "0", "Default", 2, 0, 0);
        Check(s, FlooringPlacementMainlineTests.Request(s, "328", "0", "Default", 2, 0, 0), 2);
    }

    [Fact]
    public void SignCarriesInventoryStack()
    {
        const string type = "StardewValley.Objects.Sign";
        var s = SignPlacementMainlineTests.Snapshot("37", "(BC)37", "display_item_sign", type, false);
        Check(s, SignPlacementMainlineTests.Request(s, "37", "(BC)37", "display_item_sign", type, false), 2);
    }

    [Fact]
    public void FenceCarriesInventoryStack()
    {
        var s = FencePlacementMainlineTests.Snapshot("322", false, 100, false, 198, 202, 198, 202);
        Check(s, FencePlacementMainlineTests.Request(s, "322", false, 100, false, 198, 202, 198, 202), 2);
    }

    [Fact]
    public void FurnitureCarriesInventoryStack()
    {
        const string type = "StardewValley.Objects.Furniture";
        var s = FurniturePlacementMainlineTests.Snapshot(type, type, 0, 0, 2, 1, false);
        Check(s, FurniturePlacementMainlineTests.Request(s, type, type, 0, 0, 2, 1, false, 398), 1);
    }

    [Fact]
    public void OtherPlacementsKeepTheirOriginalWireContract()
    {
        var s = CookoutKitPlacementMainlineTests.Snapshot(2, true);
        var queue = new ActionQueueCompiler().Compile(CookoutKitPlacementMainlineTests.Request(s), s);
        var item = Assert.Single(queue.Items);
        Assert.Equal("pending", item.Status);
        Assert.Null(LiveRequestFactory.Build(new(), JsonSerializer.SerializeToNode(item)!.AsObject(), s.StateHash,
            queue.QueueId, item.OptionId).ExpectedStackBefore);
    }

    private static void Check(SnapshotEnvelope s, SmallModelActionEnvelope request, int stack)
    {
        var queue = new ActionQueueCompiler().Compile(request, s);
        var item = Assert.Single(queue.Items);
        Assert.Equal("pending", item.Status);
        var wire = JsonSerializer.SerializeToNode(item)!.AsObject();
        var parameters = wire["normalized_command"]!["parameters"]!.AsArray();
        Assert.DoesNotContain(parameters, p => p!["name"]!.ToString() == "expected_stack_before");
        TrainingExecutionRequest Send() => LiveRequestFactory.Build(new(), wire, s.StateHash, queue.QueueId, item.OptionId);
        var result = Send();
        Assert.Equal(stack, result.ExpectedStackBefore);
        Assert.Equal(2, result.InventorySlotIndex);
        Assert.Equal(item.OptionId, result.OptionId);

        var alias = new JsonObject { ["name"] = "expected_stack_before", ["value"] = stack.ToString() };
        parameters.Add(alias);
        Assert.Equal(stack, Send().ExpectedStackBefore);
        alias["value"] = (stack + 1).ToString();
        Assert.Throws<InvalidOperationException>(Send);
        alias["name"] = "inventory_stack_before";
        Assert.Throws<InvalidOperationException>(Send);
        alias["value"] = "not-a-count";
        Assert.Throws<InvalidOperationException>(Send);
    }
}
