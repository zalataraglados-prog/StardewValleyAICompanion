using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed class DirectApproachTests
{
    [Theory]
    [InlineData("pet_daily_interaction", 12, 10, 120)]
    [InlineData("fill_pet_bowl", 20, 20, 120)]
    [InlineData("pan_ore_spot", 12, 10, 180)]
    [InlineData("rummage_garbage", 97, 80, 45)]
    public void FirstInteractionPaysForDetourAndRechecksDistance(string kind, int x, int y, int fixedTicks)
    {
        var (source, option) = kind switch
        {
            "pan_ore_spot" => (PanningMainlineTests.StateJson(11), "foraging.pan_ore_spot"),
            "rummage_garbage" => (GarbageCanMainlineTests.StateJson("ready", false, 7, "projection-a"), "foraging.rummage_garbage"),
            "fill_pet_bowl" => (PetCareMainlineTests.PetBowlStateJson(), "farm.care_for_pets"),
            _ => (PetCareMainlineTests.PetStateJson(), "farm.care_for_pets")
        };
        var root = JsonNode.Parse(source)!;
        root["player"]!["tile_x"]!["value"] = x - 7;
        root["player"]!["tile_y"]!["value"] = y;
        var blocked = new List<(int X, int Y)> { (x, y), (x, y - 1), (x, y + 1), (x + 1, y) };
        blocked.AddRange(Enumerable.Range(0, y + 3).Select(i => (x - 4, i)));
        root["locations"]!["collision_grid"]!["value"]!["notable_tiles"] = JsonSerializer.SerializeToNode(
            blocked.Select(p => new { tile_x = p.X, tile_y = p.Y, collision_blocked = true }));
        var s = PetCareMainlineTests.Snapshot(root.ToJsonString());
        var options = new CandidateOptionAvailabilityEvaluator().Evaluate(s, [option], true);
        var candidate = Assert.Single(new EventCandidateRanker().Rank(new(), options).Where(c => c.Kind == kind));
        var minutes = GameClockBudgetPolicy.TicksToGameMinutes(12 * 60 + fixedTicks)
            + (kind == "pet_daily_interaction" ? 1 : 0);
        SmallModelPlanEnvelope Plan(int budget) => new DailyPlanCompiler().CompileJointRequest(new()
        {
            StateHash = s.StateHash, UseJointCalendar = true, RankedEventCandidates = [candidate]
        }, s, 900, budget, 100);
        Assert.Empty(Plan(minutes - 1).Steps);
        var plan = Plan(minutes);
        Assert.Equal(minutes, plan.Steps.Sum(step => step.EstimatedMinutes));
        Assert.Equal((x - 1, y), PlanTileProjection.EndTile(s, plan.Steps, plan.Steps.Length));
        var queue = new ActionQueueCompiler().Compile(plan, s);
        Assert.Equal("pending", queue.Status);
        Assert.Equal(minutes, new TimeBudgetValidator().Validate(new() { InGameTime = 900 }, queue).RequiredMinutes);
        var work = plan.Steps[^1];
        work.Parameters.Single(p => p.Name == AdjacentWorkApproach.Tiles(work.Kind)).Value = "6";
        var changed = new ActionQueueCompiler().Compile(plan, s);
        Assert.Equal("blocked", changed.Status);
        Assert.Contains("interaction_route_changed", changed.CompilerDiagnostics);
        candidate.Parameters.Single(p => p.Name == "max_movement_tiles").Value = "11";
        Assert.Empty(Plan(minutes).Steps);
    }
}
