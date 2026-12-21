using System.Text.Json;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Training;
using StardewAI.Core.Training;

namespace StardewAI.Backend.Tests;

public sealed partial class JointDailyCalendarIntegrationTests
{
    private static PolicyEventCandidatePrediction LocalJob(int x, int rank, bool swing, int amount = 10)
    {
        var distance = Math.Abs(58 - x);
        var drops = JsonSerializer.Serialize(new[] { new { qualifiedItemId = "(O)388", quantityMin = amount, quality = 0 } });
        return new()
        {
            CandidateId = $"work{x}", TileX = x, TileY = 17, LocationId = "Farm", Rank = rank,
            OptionId = swing ? "foraging.chop_wild_tree" : "foraging.harvest_tree_product",
            Kind = swing ? "clear_obstacle_tile" : "harvest_tree_product",
            Available = true, TimelineStatus = "ready_now", AllowedNow = true, AllowedToday = true,
            EnergyCost = swing ? 29 : 0, EstimatedTicks = distance * 60 + (swing ? 1134 : 180),
            QualifiedItemId = swing ? "" : "(O)311", Quantity = swing ? 0 : 1,
            ExpectedEffect = swing
                ? $"move_to_adjacent={x},16;max_tool_swings=8;expected_trees_chopped_before=6;expected_trees_chopped_after=7"
                : $"tree_product_stand_tile={x},16;tree_product_interaction_tile={x},17;max_movement_tiles=512",
            Parameters =
            [
                new() { Name = "stand_tile_x", Value = x.ToString() }, new() { Name = "stand_tile_y", Value = "16" },
                new() { Name = "route_distance_tiles", Value = distance.ToString() },
                new() { Name = swing ? "tree_chop_guaranteed_minimum_outputs_json" : "max_movement_tiles",
                    Value = swing ? drops : "512" }
            ]
        };
    }

    private static SmallModelPlanEnvelope OptionalLocal(PolicyEventCandidatePrediction[] rows,
        int energy = 80, bool compare = true, string[]? primary = null, string[]? required = null)
    {
        var source = Evening(1900);
        return new DailyPlanCompiler().CompileJointRequest(new()
        {
            StateHash = source.StateHash, UseJointCalendar = true, PlanDayClose = true,
            GoalId = "grandpa.maximum_21", CompareOptionalLocalWork = compare, RankedEventCandidates = rows,
            PrimaryCandidateIds = primary, RequiredCandidateIds = required
        }, source, 1900, 360, energy);
    }

    [Fact]
    public void LocalWorkChoosesAnAdjacentPairButDoesNotIssueAnotherOldCounter()
    {
        var first = LocalJob(43, 1, true);
        var second = LocalJob(45, 2, true, 12);
        var distant = LocalJob(6, 3, false);
        var result = OptionalLocal([first, second, distant]);
        var selected = Assert.Single(result.CandidateAudit.Where(a => a.Decision == "accepted"));
        Assert.Contains("optional_local_pair_replan_after_first", selected.Reasons);
        Assert.Single(result.Steps.Where(s => s.Kind == "clear_obstacle"));
        Assert.Single(result.Steps.SelectMany(s => s.Parameters).Where(p => p.Name == "expected_trees_chopped_before" && p.Value == "6"));
        Assert.Empty(OptionalLocal([distant]).Steps);
        Assert.Empty(OptionalLocal([first, second], energy: 29).Steps);
        Assert.DoesNotContain(OptionalLocal([first, second], energy: 58).CandidateAudit,
            a => a.Reasons.Contains("optional_local_pair_replan_after_first"));
    }

    [Fact]
    public void LocalWorkComparesAgainstGoingHomeAndDoesNotDiscountLostOutput()
    {
        var far = LocalJob(4, 1, false);
        var onWay = LocalJob(67, 2, false);
        var result = OptionalLocal([far, onWay]);
        Assert.Equal(67, Assert.Single(result.Steps).TargetTileX);
        Assert.Contains("optional_local_detour_deferred", result.CandidateAudit[0].Reasons);
        var inferior = LocalJob(58, 2, true, 1);
        var better = LocalJob(54, 1, true);
        Assert.Equal(54, OptionalLocal([better, inferior], energy: 40).Steps.Last().TargetTileX);
        inferior = LocalJob(58, 2, true, 11);
        Assert.Equal(58, OptionalLocal([better, inferior], energy: 40).Steps.Last().TargetTileX);
    }

    [Fact]
    public void LocalWorkOnlyFiltersAutonomousUnboundExtras()
    {
        var row = LocalJob(2, 1, false);
        Assert.Empty(OptionalLocal([row]).Steps);
        Assert.Single(OptionalLocal([row], compare: false).Steps);
        Assert.Single(OptionalLocal([row], primary: [row.CandidateId]).Steps);
        Assert.Single(OptionalLocal([row], required: [row.CandidateId]).Steps);
        row.Parameters = [..row.Parameters, new() { Name = "quest_id", Value = "example" }];
        Assert.Single(OptionalLocal([row]).Steps);
    }

    [Fact]
    public async Task LocalWorkActualGlobalRequestOptsInOnlyWithoutADirection()
    {
        using var unresolved = new PrimaryRuntimeHandler { ResolutionStatus = "no_actionable_direction" };
        await BuildPrimaryRuntime(unresolved, true, true, false);
        Assert.True(unresolved.CompileRequest!.CompareOptionalLocalWork);
        using var resolved = new PrimaryRuntimeHandler { Reselect = true };
        await BuildPrimaryRuntime(resolved, true, true, false);
        Assert.False(resolved.CompileRequest!.CompareOptionalLocalWork);
    }
}
