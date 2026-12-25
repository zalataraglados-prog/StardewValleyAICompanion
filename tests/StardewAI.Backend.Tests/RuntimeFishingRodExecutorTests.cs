using System.Reflection;
using System.Text.Json;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed class RuntimeFishingRodExecutorTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [InlineData(null)]
    public void CastRequestBindsRodAndEnchantmentOnlyWhenProjected(bool? efficient)
    {
        const string option = "executor.catch_fish";
        var item = new ActionQueueItem
        {
            OptionId = option, QueueItemId = "cast", NormalizedCommand = new()
            {
                OptionId = option, StateHash = "state", Parameters =
                [
                    new() { Name = "rod_slot_index", Value = "2" },
                    new() { Name = "rod_qualified_item_id", Value = "(T)IridiumRod" }
                ]
            }
        };
        if (efficient.HasValue)
            item.NormalizedCommand.Parameters = [.. item.NormalizedCommand.Parameters,
                new() { Name = "rod_is_efficient", Value = efficient.Value.ToString() }];
        Assert.Equal(efficient.HasValue, ActionQueueDispatchReadinessService.RequiresFishingCheck(
            option, key => item.NormalizedCommand.Parameters.FirstOrDefault(p => p.Name == key)?.Value));
        var build = typeof(LiveTrainingOptions).Assembly.GetType("Program", true)!
            .GetMethod("BuildExecutionRequest", BindingFlags.Static | BindingFlags.NonPublic)!;
        var request = (TrainingExecutionRequest)build.Invoke(null,
            [new LiveTrainingOptions(), JsonSerializer.SerializeToNode(item), "state", "queue", "fishing.catch_fish"])!;
        var wire = JsonSerializer.Deserialize<TrainingExecutionRequest>(JsonSerializer.Serialize(request))!;
        Assert.Equal(2, wire.RodSlotIndex);
        Assert.Equal(efficient, wire.ExpectedRodEfficient);
        Assert.Equal(efficient.HasValue ? "(T)IridiumRod" : null, wire.ExpectedRodQualifiedItemId);
    }
}
