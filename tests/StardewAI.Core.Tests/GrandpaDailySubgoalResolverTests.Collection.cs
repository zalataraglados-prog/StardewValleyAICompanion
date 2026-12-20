using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Goals;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed partial class GrandpaDirectionDailyCandidateBindingTests
{
    [Theory]
    [InlineData("local", true)]
    [InlineData("none", false)]
    [InlineData("blocked", false)]
    [InlineData("unavailable", false)]
    [InlineData("gate", false)]
    [InlineData("already_watered", false)]
    [InlineData("too_late", false)]
    [InlineData("exhausted", false)]
    [InlineData("unknown_progress", false)]
    [InlineData("unknown_date", false)]
    [InlineData("inconsistent", false)]
    [InlineData("finish", false)]
    [InlineData("slack", true)]
    [InlineData("pressure", false)]
    [InlineData("last_day", false)]
    public void ProtectedFirstShipmentYieldsOnlyToFeasibleWorkWithSlack(string scenario, bool deferred)
    {
        var frame = CollectionFrame(scenario);
        var ship = CollectionRow("material", true);
        var job = DailyPlanJointCalendarTests.Work("water", 1, scenario == "too_late" ? 900 : 3);
        job.Available = true;
        job.OptionId = "farm.maintain_crops";
        if (scenario == "blocked") job.BlockReasons = ["blocked"];
        if (scenario == "unavailable") job.Available = false;
        if (scenario == "gate") job.GateReasons = ["gated"];
        if (scenario == "exhausted") job.EnergyCost = 500;
        var resolver = new GrandpaDailySubgoalResolver();
        PolicyEventCandidatePrediction[] rows = scenario == "none" ? [ship] : [ship, job];
        var decision = resolver.ResolveWithBinding(frame, "grandpa.maximum_21", rows);
        var rebound = resolver.ApplyBindingProvenance(rows, decision);
        if (deferred)
        {
            Assert.Equal("protected_first_shipment_deferred_for_local_work", decision.GoalResolution.Reason);
            Assert.Empty(decision.BoundCandidates);
            Assert.DoesNotContain(ship, rebound);
        }
        else
        {
            Assert.Equal("complete_full_shipment", decision.GoalResolution.DirectionId);
            Assert.Contains(ship, rebound);
        }
    }

    [Theory]
    [InlineData("local", false)]
    [InlineData("finish_pair", true)]
    [InlineData("last_day", true)]
    public void OrdinaryProgressRemainsBoundAndProtectedStockCannotLeakBack(string scenario, bool includeHeld)
    {
        var frame = CollectionFrame(scenario);
        var ordinary = CollectionRow("spare", false);
        var held = CollectionRow("material", true);
        var resolver = new GrandpaDailySubgoalResolver();
        var result = resolver.ResolveWithBinding(frame, "grandpa.maximum_21", [held, ordinary], ["earn_money"]);
        Assert.Equal("complete_full_shipment", result.GoalResolution.DirectionId);
        var rebound = resolver.ApplyBindingProvenance([ordinary, held], result);
        Assert.Contains(ordinary, rebound);
        Assert.Equal(includeHeld, rebound.Contains(held));
        Assert.Equal(includeHeld, result.GoalResolution.BoundCandidateIds.Contains(held.CandidateId));
        Assert.Equal(includeHeld, result.BoundCandidates.Any(row => row.CandidateId == held.CandidateId));
        var exact = new GrandpaDirectionDailyCandidateBinding().Bind(new()
        {
            StateHash = frame.StateHash, DirectionId = "complete_full_shipment", RankedCandidates = [held]
        }, frame);
        Assert.Equal("ready", exact.BindingStatus);
    }

    private static PolicyEventCandidatePrediction CollectionRow(string id, bool held) => new()
    {
        CandidateId = "ship:" + id, OptionId = "economy.ship_items", Kind = "ship_inventory_item_to_bin",
        Available = true, AllowedNow = true, AllowedToday = true, TimelineStatus = "ready_now", CanShip = true,
        QualifiedItemId = "(O)" + id, Quantity = 1, FullShipmentKnown = true, FullShipmentEligible = true,
        FullShipmentAlreadyShipped = false, FullShipmentContributes = true, FullShipmentCurrentShippedCount = 0,
        Parameters = held ? [new() { Name = "teacher_first_shipment_only", Value = "true" }] : []
    };

    private static SnapshotEnvelope CollectionFrame(string scenario)
    {
        var frame = GrandpaSnapshot();
        static JsonNode Field(object value) => JsonSerializer.SerializeToNode(new { status = "available", value })!;
        var player = JsonSerializer.SerializeToNode(frame.State["player"])!;
        player["tile_x"] = Field(1);
        player["tile_y"] = Field(2);
        player["inventory"] = Field(new[] { new { slot_index = 0, runtime_type = "StardewValley.Tools.WateringCan" } });
        frame.State["player"] = JsonSerializer.SerializeToElement(player);
        frame.State["current_location"] = JsonSerializer.SerializeToElement(new
        {
            crops = Field(new[] { new { tile_x = 1, tile_y = 1, needs_watering = scenario != "already_watered" } })
        });
        frame.State["locations"] = JsonSerializer.SerializeToElement(new
            { collision_grid = Field(new { width = 8, height = 8, notable_tiles = new object[0] }) });
        frame.State["menus"] = JsonSerializer.SerializeToElement(new { active_menu = Field(new { is_open = false }) });
        var missing = scenario switch { "finish" => 1, "finish_pair" => 2, _ => 8 };
        const int end = GrandpaEvaluationGoalDefinition.InitialEvaluationTotalDayExclusive;
        var day = scenario switch
        {
            "slack" => end - missing - 1, "pressure" => end - missing, "last_day" => end - 1, _ => 0
        };
        var time = JsonSerializer.SerializeToNode(frame.State["time"])!;
        time["total_days"] = JsonSerializer.SerializeToNode(new
            { status = scenario == "unknown_date" ? "unavailable" : "available", value = day });
        frame.State["time"] = JsonSerializer.SerializeToElement(time);
        var progress = JsonSerializer.SerializeToNode(frame.State["world_progress"])!;
        progress["full_shipment_progress"] = JsonSerializer.SerializeToNode(new
        {
            status = scenario == "unknown_progress" ? "unavailable" : "available",
            value = new { eligible_item_count = 8, shipped_eligible_item_count = scenario == "inconsistent" ? 1 : 8 - missing,
                missing_item_count = missing }
        });
        frame.State["world_progress"] = JsonSerializer.SerializeToElement(progress);
        frame.StateHash = SnapshotHash.ComputeStateHash(frame.State);
        return frame;
    }
}
