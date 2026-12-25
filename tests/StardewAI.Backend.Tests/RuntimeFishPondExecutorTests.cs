using System.Reflection;
using System.Text.Json;
using StardewAI.Contracts.Execution;
using StardewAI.Core.Execution;
using StardewAI.LiveTrainingLoop;
using StardewAI.Contracts.Training;

namespace StardewAI.Backend.Tests;

public sealed class RuntimeFishPondExecutorTests
{
    [Fact]
    public void FishPondRequestCarriesTypedBeforeAndAfterState()
    {
        var request = new TrainingExecutionRequest
        {
            OptionId = "executor.complete_fish_pond_request",
            BuildingTileX = 10,
            BuildingTileY = 20,
            FishTypeItemId = "698",
            ExpectedFishCount = 1,
            ExpectedMaximumOccupantsBefore = 1,
            ExpectedMaximumOccupantsAfter = 3,
            ExpectedNeededItemCountAfter = -1,
            RequestItemToolbarSlotsJson = "[{\"slot_index\":0}]"
        };
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var result = JsonSerializer.Deserialize<TrainingExecutionRequest>(JsonSerializer.Serialize(request, options), options)!;

        Assert.Equal(10, result.BuildingTileX);
        Assert.Equal(3, result.ExpectedMaximumOccupantsAfter);
        Assert.Equal(-1, result.ExpectedNeededItemCountAfter);
        Assert.Contains("slot_index", result.RequestItemToolbarSlotsJson);
    }

    [Fact]
    public void LiveRequestCarriesSeparatePhysicalSlotsAndPerStackConsumption()
    {
        const string option = "executor.complete_fish_pond_request";
        const string raw = """
            [{"slot_index":0,"stack":2,"qualified_item_id":"(O)749","runtime_type":"StardewValley.Object"},
             {"slot_index":2,"stack":3,"qualified_item_id":"(O)749","runtime_type":"StardewValley.Object"}]
            """;
        var item = new ActionQueueItem
        {
            OptionId = option, QueueItemId = "pond", NormalizedCommand = new()
            {
                OptionId = option, StateHash = "state", Parameters =
                [
                    new() { Name = "qualified_item_id", Value = "(O)749" },
                    new() { Name = "quantity", Value = "3" },
                    new() { Name = "request_item_toolbar_slots_json", Value = raw },
                    new() { Name = FishPondRequestAllocation.CountsParameter, Value = "[1,2]" }
                ]
            }
        };
        Assert.True(ActionQueueDispatchReadinessService.RequiresMaterialGuard(option, null));
        Assert.False(ActionQueueDispatchReadinessService.RequiresMaterialGuard("executor.collect_fish_pond_output", null));
        var build = typeof(LiveTrainingOptions).Assembly.GetType("Program", true)!
            .GetMethod("BuildExecutionRequest", BindingFlags.Static | BindingFlags.NonPublic)!;
        var request = (TrainingExecutionRequest)build.Invoke(null,
            [new LiveTrainingOptions(), JsonSerializer.SerializeToNode(item), "state", "queue", "fishing.service_fish_ponds"])!;
        var wire = JsonSerializer.Deserialize<TrainingExecutionRequest>(JsonSerializer.Serialize(request))!;
        Assert.Equal(raw, wire.RequestItemToolbarSlotsJson);
        Assert.Equal("[1,2]", wire.RequestItemTakeCountsJson);
        Assert.True(FishPondRequestAllocation.TryBind(wire.RequestItemToolbarSlotsJson, wire.QualifiedItemId,
            wire.Quantity, wire.RequestItemTakeCountsJson, out var plan));
        var order = new List<(int, int)>();
        for (var i = 0; i < 3; i++)
        {
            Assert.True(FishPondRequestAllocation.TryNext(plan, i, out var slot, out var stack));
            order.Add((slot, stack));
        }
        Assert.Equal(new[] { (0, 2), (2, 3), (2, 2) }, order);
        Assert.False(FishPondRequestAllocation.TryNext(plan, 3, out var missing, out _));
        Assert.Equal(-1, missing);
        foreach (var invalid in new[] { "[3,0]", "[1,1]", "[-1,4]", "[0,2,1]", "null", "[]" })
            Assert.False(FishPondRequestAllocation.TryBind(raw, "(O)749", 3, invalid, out _));
        Assert.False(FishPondRequestAllocation.TryBind(raw.Replace("index\":2", "index\":12"), "(O)749", 3, null, out _));
    }

    [Fact]
    public void RuntimeFishPondPathUsesNativeCheckActionWithoutDirectStateMutation()
    {
        var source = RuntimeHarnessSources.All;
        var start = source.IndexOf("private void StartFishPondService", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var runtime = source[start..];

        Assert.Contains("StartFishPondService(pending);", source);
        Assert.Contains("active.Location.checkAction(", runtime);
        Assert.Contains("active.Pond.hasCompletedRequest.Value", runtime);
        Assert.Contains("active.Pond.output.Value is null", runtime);
        Assert.DoesNotContain("gainExperience(", runtime);
        Assert.DoesNotMatch(@"active\.Pond\.output\.Value\s*=(?!=)", runtime);
        Assert.DoesNotMatch(@"active\.Pond\.maxOccupants\.Value\s*=(?!=)", runtime);
        Assert.DoesNotMatch(@"active\.Pond\.neededItemCount\.Value\s*=(?!=)", runtime);
    }
}
