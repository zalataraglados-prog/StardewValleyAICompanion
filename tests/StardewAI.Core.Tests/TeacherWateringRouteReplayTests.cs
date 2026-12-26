using System.Text.Json;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed class TeacherWateringRouteReplayTests
{
    [Fact]
    public void ShorterOrderMustWaterEveryTileAndReturnToTheSameEndStand()
    {
        var (snapshot, plan, queue) = Source();
        var original = JsonSerializer.Serialize(plan);
        var result = TeacherWateringRouteReplay.Review(snapshot, plan, queue);
        Assert.Equal(5, result.Alternatives.Length);
        Assert.Equal(5, result.Alternatives.Select(a => string.Join(";", a.Route!.Order)).Distinct().Count());
        Assert.Equal(10, result.Reference.End.MovementTileCount);
        var best = result.Alternatives.MaxBy(a => a.MinutesSaved)!;
        Assert.Equal(6, best.Route!.End.MovementTileCount);
        Assert.Equal(3, best.MinutesSaved);
        Assert.Equal(result.Reference.Water, best.Route.Water);
        Assert.Equal(result.Reference.Energy, best.Route.Energy);
        Assert.Equal(result.Reference.Order.Order(), best.Route.Order.Order());
        Assert.Contains(result.Alternatives, a => a.Status == "different_end_position" && a.MinutesSaved is null);
        Assert.Equal(original, JsonSerializer.Serialize(plan));
    }

    [Theory]
    [InlineData("origin")]
    [InlineData("actor")]
    [InlineData("missing")]
    [InlineData("target")]
    [InlineData("blocked")]
    [InlineData("water")]
    [InlineData("window")]
    public void NoCreditForIncompleteOrInfeasibleRoutes(string change)
    {
        var (snapshot, plan, queue) = Source(change == "water" ? 2 : 10, change == "window" ? 1850 : 600);
        switch (change)
        {
            case "origin": queue.StateHash = "other"; break;
            case "actor": queue.Items[0].NormalizedCommand.Actor.ControlSurface = "other"; break;
            case "missing": queue.Items = queue.Items[..^1]; break;
            case "target": queue.Items[0].NormalizedCommand.Parameters.Single(p => p.Name == "target_tile_x").Value = "5"; break;
            case "blocked": queue.Items[0].Status = "blocked"; break;
        }
        Assert.Throws<InvalidDataException>(() => TeacherWateringRouteReplay.Review(snapshot, plan, queue));
    }

    [Fact]
    public void FollowupChargesTravelFromEachActualEndAndKeepsAllWateringObligations()
    {
        var (snapshot, plan, queue) = Source(withFollowup: true);
        var result = TeacherWateringRouteReplay.ProjectThroughMove(
            snapshot, plan, queue, ["water:Farm:4,2", "water:Farm:10,2"], 1, 2);
        Assert.Equal(5 + 1 + 6, result.Alternatives.Length);
        Assert.Equal(12, result.Alternatives.Select(a => string.Join(";", a.Route!.Order)).Distinct().Count());
        Assert.Equal(5, result.Reference.Water);
        Assert.Equal(10, result.Reference.Energy);
        Assert.All(result.Alternatives, a =>
        {
            Assert.Equal("same_service", a.Status);
            Assert.Equal((1, 2), (a.Route!.End.EndTileX, a.Route.End.EndTileY));
            Assert.Equal(result.Reference.Order.Order(), a.Route.Order.Order());
            Assert.Equal(result.Reference.Water, a.Route.Water);
            Assert.Equal(result.Reference.Energy, a.Route.Energy);
        });
        Assert.Contains(result.Alternatives, a => a.MinutesSaved > 0 && a.Route!.Order.Take(3).Contains("water:Farm:4,2"));
    }

    [Theory]
    [InlineData(4, 1, "water:Farm:4,2")]
    [InlineData(10, 12, "water:Farm:4,2")]
    [InlineData(10, 1, "water:Farm:6,2")]
    [InlineData(10, 1, "water:Farm:5,2")]
    public void FollowingLegCannotBorrowWaterRepeatTilesOrAssumeMissingAccess(int water, int x, string id)
    {
        var (snapshot, plan, queue) = Source(water, withFollowup: true);
        Assert.Throws<InvalidDataException>(() => TeacherWateringRouteReplay.ProjectThroughMove(
            snapshot, plan, queue, [id, "water:Farm:10,2"], x, 2));
    }

    private static (SnapshotEnvelope, SmallModelPlanEnvelope, ActionQueueEnvelope) Source(
        int water = 10, int time = 600, bool withFollowup = false)
    {
        int[] first = [6, 2, 8];
        int[] plots = withFollowup ? [.. first, 4, 10] : first;
        static object Field(object value) => new { value, status = "available", read_at_tick = 1, confidence = 1,
            source = new { kind = "game_object", path = "test" }, adapter = "test" };
        var state = new Dictionary<string, JsonElement>
        {
            ["time"] = JsonSerializer.SerializeToElement(new { time = Field(time), season = Field("spring"), weather = Field("sun") }),
            ["player"] = JsonSerializer.SerializeToElement(new
            {
                location_id = Field("Farm"), tile_x = Field(1), tile_y = Field(2), energy = Field(80),
                inventory = Field(new[] { new { slot_index = 0, qualified_item_id = "(T)WateringCan", stack = 1 } }),
                watering_can_state = Field(new { projection_status = "exact_vanilla_power_zero",
                    runtime_type = "StardewValley.Tools.WateringCan", water_left = water, capacity = 40,
                    is_bottomless = false, slot_index = 0, energy_cost_per_power_zero_action = 2 })
            }),
            ["current_location"] = JsonSerializer.SerializeToElement(new
            {
                crops = Field(plots.Select(x => new { tile_x = x, tile_y = 2, needs_watering = true })),
                planting_context = Field(new { hoe_dirt_tiles = Array.Empty<object>() })
            }),
            ["locations"] = JsonSerializer.SerializeToElement(new { collision_grid = Field(new
                { location_id = "Farm", width = 12, height = 6, notable_tiles = Array.Empty<object>() }) }),
            ["menus"] = JsonSerializer.SerializeToElement(new { active_menu = Field(new { is_open = false, type = "none" }) })
        };
        var snapshot = new SnapshotEnvelope { State = state, StateHash = SnapshotHash.ComputeStateHash(state),
            GameTick = 1, Completeness = "complete" };
        var options = new CandidateOptionAvailabilityEvaluator().Evaluate(snapshot, ["farm.maintain_crops"], true);
        var ranked = new EventCandidateRanker().Rank(new BaselineTrainingReport(), options)
            .Where(c => first.Contains(c.TileX!.Value)).ToArray();
        foreach (var candidate in ranked)
            candidate.Rank = Array.IndexOf(first, candidate.TileX!.Value) + 1;
        var plan = new DailyPlanCompiler().CompileWithJointCalendar(ranked, snapshot.StateHash, time);
        Assert.Equal(3, plan.Steps.Length);
        return (snapshot, plan, new ActionQueueCompiler().Compile(plan, snapshot));
    }
}
