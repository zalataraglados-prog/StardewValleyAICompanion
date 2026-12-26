using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;

namespace StardewAI.Core.Tests;

public sealed class ItemUseRequestTests
{
    [Fact]
    public void FireworkPreservesZeroRemainingAndTarget()
    {
        var s = FireworkMainlineTests.Snapshot("893", "(O)893", 0, 256);
        var result = Check(s, FireworkMainlineTests.Request(s, "893", "(O)893", 0, 256), 1, 0);
        Assert.Equal(11, result.TargetTileX);
        Assert.Equal(10, result.TargetTileY);
        Assert.Equal(0, result.ExpectedFireworkType);
        Assert.Equal(256, result.ExpectedFireworkSourceRectX);
    }

    [Theory]
    [InlineData(false, "summon_after_1500ms", 1500)]
    [InlineData(true, "already_adjacent_no_warp", 0)]
    public void HorseFluteKeepsTheStack(bool nearby, string outcome, int delay)
    {
        var s = HorseFluteMainlineTests.Snapshot(nearby);
        var result = Check(s, HorseFluteMainlineTests.Request(s, nearby, outcome, delay), 1, 1);
        Assert.Equal(outcome, result.HorseFluteExpectedResult);
        Assert.Equal(delay, result.HorseFluteUseDelayMs);
        Assert.Equal(result.OwnedHorseId, result.TeamEventStableHorseId);
    }

    [Fact]
    public void ReturnScepterKeepsToolAndDistinctSource()
    {
        var s = ReturnScepterMainlineTests.Snapshot("FarmHouse", "FarmHouse", 64, 15, false);
        var result = Check(s, ReturnScepterMainlineTests.Request(s, "FarmHouse", "FarmHouse", 64, 15, false), 1, 1);
        Assert.Equal("Town", result.LocationId);
        Assert.Equal("Farm", result.ReturnScepterDestinationLocationId);
        Assert.Equal(64, result.ReturnScepterFrontDoorTileX);
    }

    [Fact]
    public void MonsterMuskConsumesOne()
    {
        var s = MonsterMuskMainlineTests.Snapshot(false, 0);
        var result = Check(s, MonsterMuskMainlineTests.Request(s, false, 0), 2, 1);
        Assert.Equal("24", result.MonsterMuskBuffId);
        Assert.False(result.MonsterMuskBuffActiveBefore);
    }

    [Fact]
    public void RainTotemKeepsWeatherContext()
    {
        var s = RainTotemMainlineTests.Snapshot("Farm", "Default", "", "Default");
        var result = Check(s, RainTotemMainlineTests.Request(s, "Farm", "Default", "", "Default"), 2, 1);
        Assert.Equal("Default", result.RainTotemAffectedLocationContextId);
        Assert.Equal(100, result.RainTotemTomorrowTotalDays);
    }

    [Fact]
    public void TreasureTotemKeepsProjectedSpawns()
    {
        var s = TreasureTotemMainlineTests.Snapshot();
        var result = Check(s, TreasureTotemMainlineTests.Request(s), 2, 1);
        Assert.Equal(3, result.TreasureTotemExpectedSpawnCount);
        Assert.Equal(6, result.TreasureTotemsUsedAfter);
    }

    [Theory]
    [InlineData("688", "Farm", 48, 7)]
    [InlineData("689", "Mountain", 31, 20)]
    [InlineData("690", "Beach", 20, 4)]
    [InlineData("261", "Desert", 35, 43)]
    [InlineData("886", "IslandSouth", 11, 11)]
    public void WarpTotemKeepsDestination(string id, string location, int x, int y)
    {
        var s = WarpTotemMainlineTests.Snapshot(id, location, location, x, y);
        var result = Check(s, WarpTotemMainlineTests.Request(s, id, location, location, x, y), 2, 1);
        Assert.Equal(location, result.WarpTotemEffectiveDestinationLocationId);
        Assert.Equal(x, result.WarpTotemEffectiveDestinationTileX);
        Assert.Equal(y, result.WarpTotemEffectiveDestinationTileY);
    }

    private static TrainingExecutionRequest Check(SnapshotEnvelope s, SmallModelActionEnvelope request, int before, int after)
    {
        var queue = new ActionQueueCompiler().Compile(request, s);
        var item = Assert.Single(queue.Items);
        Assert.Equal("pending", item.Status);
        var wire = JsonSerializer.SerializeToNode(item)!.AsObject();
        var parameters = wire["normalized_command"]!["parameters"]!.AsArray();
        string Field(string name) => item.NormalizedCommand.Parameters.Single(p => p.Name == name).Value;
        TrainingExecutionRequest Send() => LiveRequestFactory.Build(new(), wire, s.StateHash, queue.QueueId, item.OptionId);
        Assert.DoesNotContain(parameters, p => p!["name"]!.ToString() is "expected_stack_before" or "expected_stack_after");
        var result = Send();
        Assert.Equal(before, result.ExpectedStackBefore);
        Assert.Equal(after, result.ExpectedStackAfter);
        Assert.Equal(item.OptionId, result.OptionId);
        Assert.Equal(2, result.InventorySlotIndex);
        Assert.Equal(Field("qualified_item_id"), result.QualifiedItemId);
        Assert.Equal(Field("item_id"), result.ItemId);
        Assert.Equal(Field("native_contract"), result.NativeContract);
        Assert.Equal(Field(item.OptionId == "executor.use_return_scepter" ? "source_location_id" : "target_location"),
            result.LocationId);

        foreach (var (name, value) in new[] { ("before", before), ("after", after) })
        {
            var alias = new JsonObject { ["name"] = "expected_stack_" + name, ["value"] = value.ToString() };
            parameters.Add(alias);
            Assert.Equal(after, Send().ExpectedStackAfter);
            alias["value"] = (value + 1).ToString();
            Assert.Throws<InvalidOperationException>(Send);
            alias["name"] = "inventory_stack_" + name;
            Assert.Throws<InvalidOperationException>(Send);
            parameters.Remove(alias);
        }

        var remaining = parameters.Single(p => p!["name"]!.ToString() == "inventory_stack_after")!;
        remaining["value"] = (after + 1).ToString();
        Assert.Throws<InvalidOperationException>(Send);
        remaining["value"] = "-1";
        Assert.Throws<InvalidOperationException>(Send);
        parameters.Remove(remaining);
        Assert.Null(Send().ExpectedStackAfter);
        return result;
    }
}
