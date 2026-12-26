using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed partial class DailyPlanRouteOriginTests
{
    private static PolicyEventCandidatePrediction Shake(int stand, int cap = 512)
    {
        var row = Collect(2, false, stand, 2, stand);
        row.Kind = "harvest_tree_product";
        row.OptionId = "foraging.harvest_tree_product";
        row.EstimatedTicks = stand * 60 + 180;
        row.ExpectedEffect = $"tree_product_stand_tile={stand},1;tree_product_interaction_tile={stand},2;max_movement_tiles={cap}";
        return row;
    }

    [Theory]
    [InlineData(12, 2, 10)]
    [InlineData(12, 15, 3)]
    [InlineData(12, 12, 0)]
    public void SwingRetainsItsApproachAndEmbeddedWalkKeepsItsOwnAction(int first, int second, int tiles)
    {
        var (world, baseRequest) = ShippingPair(first);
        var swing = baseRequest.RankedEventCandidates[0];
        swing.TileY = 0;
        swing.EstimatedTicks = first * 60 + 180;
        var request = Pair(swing, Shake(second));
        var compiler = new DailyPlanCompiler();
        var tail = GameClockBudgetPolicy.TicksToGameMinutes(tiles * 60 + 180);
        var total = GameClockBudgetPolicy.TicksToGameMinutes(swing.EstimatedTicks) + tail;
        var plan = compiler.CompileJointRequest(request, world, 900, total, 100);
        Assert.Equal(["move_to_tile", "clear_obstacle", "harvest_tree_product"], plan.Steps.Select(s => s.Kind));
        Assert.Equal(tail, plan.Steps.Last().EstimatedMinutes);
        Assert.Equal(0, plan.CandidateAudit.Last().RemainingMinutesAfter);
        Assert.Contains("aggregate_time_budget_exceeded",
            compiler.CompileJointRequest(request, world, 900, total - 1, 100).CandidateAudit.Last().Reasons);
        var queue = new ActionQueueCompiler().Compile(plan, world);
        // Geometry fixture, not a native outcome.
        foreach (var item in queue.Items) item.Status = item.OptionId == "executor.harvest_tree_product" ? "pending" : "blocked";
        Assert.Equal(tail, new TimeBudgetValidator().Validate(new() { InGameTime = 900 }, queue).RequiredMinutes);
    }

    [Theory]
    [InlineData(true, 512)]
    [InlineData(false, 1)]
    public void EmbeddedWalkCannotRestoreAnUnknownOriginOrExceedItsOwnCap(bool unknown, int cap)
    {
        var first = Collect(1, true, 5, 1, 4);
        if (unknown) first.Parameters = [];
        var plan = new DailyPlanCompiler().CompileJointRequest(Pair(first, Shake(0, cap)),
            World(startX: 0), 900, 100, 100);
        Assert.Single(plan.Steps);
        Assert.Contains("route_origin_recheck_required", plan.CandidateAudit.Last().Reasons);
    }

    [Theory]
    [InlineData(14)]
    [InlineData(12)]
    public void AdjacentSwingReplacesOldWalkNotTerminalCharge(int stand)
    {
        var (world, request) = ShippingPair(12);
        var first = request.RankedEventCandidates[0];
        var second = ShippingPair(stand).Request.RankedEventCandidates[0];
        second.TileY = 0;
        second.Rank = 2;
        second.CandidateId = "another";
        first.EstimatedTicks = 12 * 60 + 180;
        second.EstimatedTicks = stand * 60 + 180;
        var plan = new DailyPlanCompiler().CompileJointRequest(Pair(first, second), world, 900, 200, 100);
        Assert.Equal(stand == 12 ? 3 : 4, plan.Steps.Length);
        if (stand != 12) Assert.Equal(GameClockBudgetPolicy.TicksToGameMinutes(120), plan.Steps[2].EstimatedMinutes);
        Assert.Equal(GameClockBudgetPolicy.TicksToGameMinutes(second.EstimatedTicks) -
            GameClockBudgetPolicy.TicksToGameMinutes(stand * 60), plan.Steps.Last().EstimatedMinutes);
    }

    private static PolicyEventCandidatePrediction Collect(int rank, bool harvest, int targetX, int targetY,
        int standX, int cap = 512)
    {
        var candidate = DailyPlanJointCalendarTests.Work("collect-" + rank, rank, 1);
        candidate.Kind = harvest ? "harvest_crop_tile" : "collect_spawned_object";
        candidate.OptionId = harvest ? "farm.maintain_crops" : "foraging.collect_spawned_objects";
        candidate.TileX = targetX;
        candidate.TileY = targetY;
        candidate.QualifiedItemId = "(O)402";
        candidate.ExpectedEffect = harvest ? "harvest_item_id=402" :
            $"spawned_object_stand_tile={standX},1;qualified_item_id=(O)402;max_movement_tiles={cap}";
        candidate.EstimatedTicks = standX * 60 + (harvest ? 60 : 30);
        candidate.Parameters =
        [
            new() { Name = "stand_tile_x", Value = standX.ToString() },
            new() { Name = "stand_tile_y", Value = "1" },
            new() { Name = "route_distance_tiles", Value = standX.ToString() },
            new() { Name = "max_movement_tiles", Value = cap.ToString() }
        ];
        return candidate;
    }

    private static DailyPlanCompileRequest Pair(PolicyEventCandidatePrediction first, PolicyEventCandidatePrediction second)
        => new() { StateHash = "world", UseJointCalendar = true,
            RequiredCandidateIds = [first.CandidateId, second.CandidateId], RankedEventCandidates = [first, second] };

    [Theory]
    [InlineData(true, true, 8, 2)]
    [InlineData(false, false, 7, 1)]
    [InlineData(true, false, 8, 1)]
    [InlineData(false, true, 7, 2)]
    public void SharedApproachIsPaidOnceAndBothInteractionsRemain(bool firstCrop, bool secondCrop, int first, int second)
    {
        var world = World(startX: 0);
        var request = Pair(Collect(1, firstCrop, 5, 1, 4), Collect(2, secondCrop, 4, 2, 4));
        var compiler = new DailyPlanCompiler();
        var budget = first + second;
        var late = compiler.CompileJointRequest(request, world, 1500, budget - 1, 100);
        Assert.Single(late.Steps);
        Assert.Contains("aggregate_time_budget_exceeded", late.CandidateAudit.Last().Reasons);
        var plan = compiler.CompileJointRequest(request, world, 1500, budget, 100);
        Assert.Equal([first, second], plan.Steps.Select(s => s.EstimatedMinutes));
        Assert.Equal(0, plan.CandidateAudit.Last().RemainingMinutesAfter);
        var queue = new ActionQueueCompiler().Compile(plan, world);
        // Geometry only; the fixture has no live crop or item payload.
        foreach (var item in queue.Items) item.Status = "pending";
        var verifier = new TimeBudgetValidator();
        var check = verifier.Validate(new() { InGameTime = 1500 }, queue);
        Assert.Equal(budget, check.RequiredMinutes);
        Assert.All(queue.Items, item => Assert.Contains(item.NormalizedCommand.Parameters,
            p => p.Name == "stand_tile_x" && p.Value == "4"));
        queue.Items[1].NormalizedCommand.Parameters.Single(p => p.Name == "budget.collection_route_tiles").Value = "3";
        Assert.False(verifier.Validate(new() { InGameTime = 1500 }, queue).FitsRequired);
    }

    [Theory]
    [InlineData(true, 5)]
    [InlineData(false, 4)]
    public void TurningBackUsesFreshSideWithoutMutatingOriginalQuote(bool crop, int tailMinutes)
    {
        var world = World(startX: 0);
        var second = Collect(2, crop, 1, 1, 0);
        var request = Pair(Collect(1, true, 5, 1, 4), second);
        var compiler = new DailyPlanCompiler();
        var late = compiler.CompileJointRequest(request, world, 1500, 8 + tailMinutes - 1, 100);
        Assert.Single(late.Steps);
        Assert.Equal(tailMinutes, late.CandidateAudit.Last().CandidateMinutes);
        var plan = compiler.CompileJointRequest(request, world, 1500, 8 + tailMinutes, 100);
        Assert.Equal([8, tailMinutes], plan.Steps.Select(s => s.EstimatedMinutes));
        Assert.Contains(plan.Steps[1].Parameters, p => p.Name == "stand_tile_x" && p.Value == "2");
        Assert.Contains(second.Parameters, p => p.Name == "stand_tile_x" && p.Value == "0");
        if (!crop)
        {
            Assert.StartsWith("spawned_object_stand_tile=2,1;", plan.Steps[1].ExpectedEffects.Single());
            Assert.StartsWith("spawned_object_stand_tile=0,1;", second.ExpectedEffect);
        }
    }

    [Fact]
    public void RepricingDoesNotCancelExtraWorkOrDiscountAnEffectOnlyPickup()
    {
        var second = Collect(2, true, 4, 2, 4);
        second.EstimatedTicks += 84;
        var legacy = Request().RankedEventCandidates[0];
        legacy.Rank = 2;
        var world = World(startX: 0);
        var compiler = new DailyPlanCompiler();
        var first = Collect(1, true, 5, 1, 4);
        var extra = compiler.CompileJointRequest(Pair(first, second), world, 1500, 100, 100);
        Assert.Equal([8, 4], extra.Steps.Select(s => s.EstimatedMinutes));
        var fixedStand = compiler.CompileJointRequest(Pair(first, legacy), world, 1500, 100, 100);
        Assert.Equal([8, 40], fixedStand.Steps.Select(s => s.EstimatedMinutes));
        Assert.Contains(fixedStand.Steps[1].Parameters, p => p.Name == "stand_tile_x" && p.Value == "1");
    }

    [Fact]
    public void UnreadableGridCannotJustifyAnEmbeddedContinuation()
    {
        var request = Pair(Collect(1, false, 5, 1, 4), Collect(2, true, 4, 2, 4));
        var plan = new DailyPlanCompiler().CompileJointRequest(request, World(gridStatus: "unavailable", startX: 0),
            1500, 100, 100);
        Assert.Single(plan.Steps);
        Assert.Contains("route_origin_recheck_required", plan.CandidateAudit.Last().Reasons);
    }

    [Theory]
    [InlineData(true, 512)]
    [InlineData(false, 1)]
    public void MissingOriginOrExceededNativeLimitDefersOnlyTheTail(bool unknown, int cap)
    {
        var first = Collect(1, true, 5, 1, 4);
        if (unknown) first.Parameters = [];
        var request = Pair(first, Collect(2, false, 1, 1, 0, cap));
        var plan = new DailyPlanCompiler().CompileJointRequest(request, World(startX: 0), 1500, 100, 100);
        Assert.Single(plan.Steps);
        Assert.Contains("route_origin_recheck_required", plan.CandidateAudit.Last().Reasons);
        Assert.Equal(92, plan.CandidateAudit.Last().RemainingMinutesAfter);
    }
}
