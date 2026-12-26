using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed class CrabPotApproachTests
{
    private static SnapshotEnvelope Beach(string kind, bool wall)
    {
        var s = kind switch
        {
            "collect_crab_pot" => CrabPotMainlineTests.Snapshot(CrabPotMainlineTests.StateJson(outputQuantity: 2)),
            "place_crab_pot" => CrabPotPlacementMainlineTests.Snapshot(2, true, 1234),
            _ => CrabPotBaitMainlineTests.Snapshot()
        };
        var offset = kind == "collect_crab_pot" ? 10 : 0;
        var player = JsonNode.Parse(s.State["player"].GetRawText())!;
        player["tile_x"]!["value"] = 5 + offset;
        player["tile_y"]!["value"] = 10;
        s.State["player"] = JsonSerializer.SerializeToElement(player);
        var locations = JsonNode.Parse(s.State["locations"].GetRawText())!;
        var blocked = new List<(int X, int Y)> { (12, 10), (12, 9), (12, 11), (13, 10) };
        if (wall) blocked.AddRange(Enumerable.Range(0, 13).Select(y => (8, y)));
        locations["collision_grid"]!["value"]!["notable_tiles"] = JsonSerializer.SerializeToNode(
            blocked.Select(p => new { tile_x = p.X + offset, tile_y = p.Y, collision_blocked = true }));
        s.State["locations"] = JsonSerializer.SerializeToElement(locations);
        return s;
    }

    private static PolicyEventCandidatePrediction Pick(SnapshotEnvelope s, string kind)
    {
        var options = new CandidateOptionAvailabilityEvaluator().Evaluate(s, ["fishing.collect_crab_pots"]);
        return Assert.Single(new EventCandidateRanker().Rank(new(), options).Where(c => c.Kind == kind));
    }

    private static SmallModelPlanEnvelope Plan(SnapshotEnvelope s, PolicyEventCandidatePrediction candidate, int minutes)
        => new DailyPlanCompiler().CompileJointRequest(new()
        {
            StateHash = s.StateHash, UseJointCalendar = true, RankedEventCandidates = [candidate]
        }, s, 900, minutes, 100);

    [Theory]
    [InlineData("place_crab_pot", 60)]
    [InlineData("load_crab_pot_bait", 45)]
    [InlineData("collect_crab_pot", 30)]
    public void JointPlanRepricesTheSpecifiedStandOnce(string kind, int operation)
    {
        foreach (var wall in new[] { false, true })
        {
            var s = Beach(kind, wall);
            var candidate = Pick(s, kind);
            var ticks = (wall ? 12 : 6) * 60 + operation;
            var minutes = GameClockBudgetPolicy.TicksToGameMinutes(ticks);
            Assert.Empty(Plan(s, candidate, minutes - 1).Steps);
            var plan = Plan(s, candidate, minutes);
            Assert.Equal(minutes, Assert.Single(plan.Steps).EstimatedMinutes);
            var queue = new ActionQueueCompiler().Compile(plan, s);
            Assert.Equal("pending", queue.Status);
            var item = Assert.Single(queue.Items);
            Assert.Equal(kind == "collect_crab_pot" ? minutes * 60 : ticks,
                Assert.Single(item.NormalizedCommand.Steps).EstimatedTicks);
            Assert.Equal(minutes, new TimeBudgetValidator().Validate(new() { InGameTime = 900 }, queue).RequiredMinutes);
            item.NormalizedCommand.Steps[0].EstimatedTicks--;
            Assert.False(new TimeBudgetValidator().Validate(new() { InGameTime = 900 }, queue).FitsRequired);
            var changed = Beach(kind, !wall);
            Assert.Contains("crab_pot_route_changed", new ActionQueueCompiler().Compile(plan, changed).CompilerDiagnostics);
        }
    }

    [Fact]
    public void ReplacingOnlyTheWalkPreservesAdditionalCostAndPlacementRefresh()
    {
        var s = Beach("place_crab_pot", true);
        var candidate = Pick(s, "place_crab_pot");
        candidate.EstimatedTicks += 90;
        var minutes = GameClockBudgetPolicy.TicksToGameMinutes(780 + 90);
        Assert.Empty(Plan(s, candidate, minutes - 1).Steps);
        var plan = new DailyPlanCompiler().CompileJointRequest(new()
        {
            StateHash = s.StateHash, UseJointCalendar = true, PrimaryCandidateIds = [candidate.CandidateId],
            RankedEventCandidates = [candidate, DailyPlanJointCalendarTests.Work("old-tail", 2, 3)]
        }, s, 900, 60, 100);
        Assert.Equal(minutes, Assert.Single(plan.Steps).EstimatedMinutes);
        Assert.Contains("rolling_horizon_fresh_replan_barrier", plan.CandidateAudit.Last().Reasons);
        var queue = new ActionQueueCompiler().Compile(plan, s);
        Assert.Equal(minutes, new TimeBudgetValidator().Validate(new() { InGameTime = 900 }, queue).RequiredMinutes);
    }
}
