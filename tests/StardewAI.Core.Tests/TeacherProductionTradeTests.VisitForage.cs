using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed partial class TeacherProductionTradeTests
{
    [Theory]
    [InlineData("needed", true)]
    [InlineData("two_sources", true)]
    [InlineData("stored", false)]
    [InlineData("held", false)]
    [InlineData("stack", true)]
    [InlineData("full", false)]
    [InlineData("gold_only", false)]
    [InlineData("other_ingredient", false)]
    [InlineData("stale_ledger", false)]
    [InlineData("unverified_source", false)]
    [InlineData("stale_distance", false)]
    [InlineData("timed", false)]
    [InlineData("quest", false)]
    [InlineData("late", false)]
    [InlineData("away", false)]
    [InlineData("explicit", false)]
    public void OptionalVisitPricesOnlyNeededForageOnItsOwnRoute(string scenario, bool collect)
    {
        var held = scenario is "held" or "stack";
        var (bag, _) = DailyPlanCatchCapacityTests.ReturnTrip(south: 2, free: scenario is "full" or "stack" ? 0 : 1,
            existing: held ? 1 : 0, pair: scenario == "two_sources");
        var (route, _) = DailyPlanRouteOriginTests.QuestMailFixture("approach");
        var (world, ledger) = Stock(1, false, days: 2);
        var bundle = Bundle(scenario == "stack" ? 2 : 1, scenario == "gold_only" ? 2 : 0);
        bundle["ingredients"]![0]!["item_id_or_category"] = scenario == "other_ingredient" ? "18" : "16";
        var farm = world.State["farm"].Deserialize<JsonObject>()!;
        var nodes = farm["material_inventory_graph"]!["value"]!["inventory_nodes"]!;
        var player = bag.State["player"].Deserialize<JsonObject>()!;
        var occupied = player["inventory"]!["value"]!.AsArray().Where(item => !item!["is_empty"]!.GetValue<bool>());
        var slots = nodes[0]!["slots"]!.AsArray();
        var template = slots[0]!;
        slots.Clear();
        foreach (var item in occupied)
        {
            var slot = template.DeepClone();
            foreach (var field in new[] { "slot_index", "qualified_item_id", "stack", "quality" })
                slot[field] = item![field]!.DeepClone();
            slots.Add(slot);
        }
        if (scenario == "stored") nodes[1]!["slots"]![0]!["qualified_item_id"] = "(O)16";
        world.State["farm"] = JsonSerializer.SerializeToElement(farm);
        WithBundles((world, ledger), [bundle]);

        player["tile_x"]!["value"] = 10;
        world.State["player"] = JsonSerializer.SerializeToElement(player);
        world.State["locations"] = route.State["locations"];
        world.State["menus"] = bag.State["menus"];
        var local = bag.State["current_location"].Deserialize<JsonObject>()!;
        var objects = local["objects"]!["value"]!.AsArray();
        objects[0]!["tile_x"] = scenario == "away" ? 2 : 16;
        if (scenario == "two_sources") objects[1]!["tile_x"] = 3;
        world.State["current_location"] = JsonSerializer.SerializeToElement(new { objects = local["objects"] });
        var options = new CandidateOptionAvailabilityEvaluator().Evaluate(world, ["foraging.collect_spawned_objects"],
            includeExecutorCalibrationOptions: false);
        var rows = new EventCandidateRanker().Rank(new(), options, "grandpa.maximum_21")
            .Where(c => c.Kind == "collect_spawned_object" && c.Available).ToArray();
        Assert.Equal(objects.Count, rows.Length);
        var pickup = rows.Single(r => r.TileX == (scenario == "away" ? 2 : 16));
        if (scenario == "two_sources")
        {
            pickup.Rank = 2;
            rows.Single(r => r != pickup).Rank = 1;
        }
        if (scenario == "stale_distance") pickup.Parameters.Single(p => p.Name == "route_distance_tiles").Value = "0";
        if (scenario == "unverified_source")
        {
            objects[0]!["projected_total_quantity"] = 2;
            world.State["current_location"] = JsonSerializer.SerializeToElement(new { objects = local["objects"] });
        }
        var visit = StorageVisit("Sam", 4, scenario == "late", 23, scenario);
        world.StateHash = SnapshotHash.ComputeStateHash(world.State);
        if (scenario != "stale_ledger") ledger.SourceStateHash = world.StateHash;
        var plan = new DailyPlanCompiler().CompileJointRequest(new()
        {
            UseJointCalendar = true, StateHash = world.StateHash, GoalId = "goal.social.raise_friendships",
            ExecutionMode = "training_singleplayer", PlanDayClose = true, CompareOptionalLocalWork = scenario != "explicit",
            RankedEventCandidates = [.. rows, visit], PrimaryCandidateIds = [visit.CandidateId]
        }, world, 600, 820, 100, ledger);
        var accepted = Assert.Single(plan.CandidateAudit.Where(a => a.Decision == "accepted"));
        Assert.Equal(collect ? pickup.CandidateId : visit.CandidateId, accepted.CandidateId);
        Assert.Equal(collect, accepted.Reasons.Contains("needed_pickup_before_visit_replan"));
        Assert.Equal(visit.CandidateId, Assert.Single(plan.PrimaryCandidateIds!));
        Assert.Equal(collect ? "collect_spawned_object" : "traverse_connector", Assert.Single(plan.Steps).Kind);
    }
}
