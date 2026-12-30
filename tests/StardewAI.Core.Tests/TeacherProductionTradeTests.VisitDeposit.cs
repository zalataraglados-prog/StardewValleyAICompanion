using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed partial class TeacherProductionTradeTests
{
    [Theory]
    [InlineData("free_slot", true)]
    [InlineData("short_for_bundle", true)]
    [InlineData("bundle_ready", false)]
    [InlineData("donation_offer", false)]
    [InlineData("quest_item", false)]
    [InlineData("unqualified_quest_item", false)]
    [InlineData("completed_quest", true)]
    [InlineData("reserved_chest", false)]
    [InlineData("rank_tie", false)]
    [InlineData("quest_unknown", false)]
    [InlineData("donate", false)]
    [InlineData("deliver", false)]
    [InlineData("ship", false)]
    [InlineData("met", true)]
    [InlineData("other_order", true)]
    [InlineData("order_complete", true)]
    [InlineData("objective_complete", true)]
    [InlineData("tag_mismatch", true)]
    [InlineData("missing_tags", false)]
    [InlineData("reserved", false)]
    [InlineData("locked", false)]
    [InlineData("unpriced", false)]
    [InlineData("explicit", false)]
    [InlineData("introduction", false)]
    [InlineData("miss_visit", false)]
    [InlineData("timed", false)]
    [InlineData("not_first", false)]
    public void FullBagBeforeVisitRetainsStockAndTheOriginalItinerary(string scenario, bool deposit)
    {
        var world = MaterialTransferTestFixture.DepositSnapshot();
        var (route, _) = DailyPlanRouteOriginTests.QuestMailFixture("approach");
        var locations = JsonSerializer.SerializeToNode(route.State["locations"])!;
        locations["collision_grid"]!["value"]!["height"] = 8;
        world.State["locations"] = JsonSerializer.SerializeToElement(locations);
        var player = JsonSerializer.SerializeToNode(world.State["player"])!;
        player["tile_x"]!["value"] = 10;
        player["tile_y"]!["value"] = 1;
        world.State["player"] = JsonSerializer.SerializeToElement(player);
        var bundle = Bundle(scenario == "bundle_ready" ? 40 : 41);
        bundle["ingredients"]![0]!["item_id_or_category"] = scenario == "free_slot" ? "388" : "390";
        if (scenario == "donation_offer")
            bundle["donation_candidates"] = JsonSerializer.SerializeToNode(new[]
                { new { inventory_slot_index = 2, qualified_item_id = "(O)390" } });
        world.State["world_progress"] = JsonSerializer.SerializeToElement(new
        {
            community_center = new { status = "available", value = new
            {
                completed = false, route_state = "undecided", max_grandpa_score_route = "community_center",
                areas_complete = new[] { false }, bundle_rows = new[] { bundle }
            } }
        });
        bool order = scenario is "donate" or "deliver" or "other_order" or "ship" or "met" or "order_complete" or
            "objective_complete" or "tag_mismatch" or "missing_tags";
        world.State["quests"] = JsonSerializer.SerializeToElement(new
        {
            special_orders = new { status = "available", value = !order ? [] : new[] { new
            {
                quest_state = scenario switch { "deliver" => "0", "order_complete" => "Complete", _ => "InProgress" },
                objectives = new[] { new
                {
                    runtime_type = scenario switch
                    {
                        "deliver" => "DeliverObjective", "ship" => "ShipObjective", "other_order" => "CollectObjective", _ => "DonateObjective"
                    },
                    current_count = scenario is "objective_complete" or "met" ? 2 : 1, max_count = 2,
                    complete = scenario == "objective_complete",
                    per_type_fields = new { available = scenario != "missing_tags", acceptable_context_tag_sets = new[]
                    {
                        scenario == "tag_mismatch"
                            ? "category_building_resources,item_wood" : "item_wood/category_building_resources"
                    } }
                } }
            } } },
            active_quests = new { status = scenario == "quest_unknown" ? "unavailable" : "available",
                value = new[] { new { accepted = true, completed = scenario == "completed_quest",
                    per_type_fields = new { available = true, item_id = scenario switch
                    {
                        "unqualified_quest_item" => "390",
                        "quest_item" or "completed_quest" => "(O)390",
                        _ => "(O)24"
                    } } } } }
        });
        world.StateHash = SnapshotHash.ComputeStateHash(world.State);
        var ledger = new StrategyCommitmentLedger { LedgerId = "storage", SourceStateHash = world.StateHash };
        var evaluator = new CandidateOptionAvailabilityEvaluator();
        var available = evaluator.EvaluateForAutonomousRuntimePlanning(world, [], ledger, prepareStorage: true);
        if (order)
        {
            var offers = new EventCandidateRanker().Rank(new(), available);
            Assert.Equal(deposit, offers.Any(c => c.Kind == "transfer_inventory_item" && c.Available));
            // Revalidate a previously offered candidate against the current order as well.
            var current = world.State["quests"];
            world.State.Remove("quests");
            world.StateHash = ledger.SourceStateHash = SnapshotHash.ComputeStateHash(world.State);
            available = new CandidateOptionAvailabilityEvaluator().EvaluateForAutonomousRuntimePlanning(
                world, [], ledger, prepareStorage: true);
            world.State["quests"] = current;
            world.StateHash = ledger.SourceStateHash = SnapshotHash.ComputeStateHash(world.State);
        }
        var row = Assert.Single(new EventCandidateRanker().Rank(new(), available)
            .Where(c => c.Kind == "transfer_inventory_item" && c.Available));
        row.Rank = scenario == "not_first" ? 3 : 1;
        if (scenario == "unpriced") row.EstimatedTicks--;
        if (scenario is "reserved" or "reserved_chest")
            ledger.MaterialReservations = [new()
            {
                NodeId = scenario == "reserved" ? "player:1" :
                    row.Parameters.Single(p => p.Name == "destination_node_id").Value,
                Status = StrategyCommitmentStatuses.Active
            }];
        if (scenario == "locked")
        {
            world.State["farm"] = MaterialTransferTestFixture.DepositSnapshot("locked").State["farm"];
            ledger.SourceStateHash = world.StateHash = SnapshotHash.ComputeStateHash(world.State);
        }
        var visit = StorageVisit("Alex", 2, scenario == "miss_visit", 23, scenario == "introduction" ? "quest" : scenario);
        if (scenario == "rank_tie") visit.Rank = 1;
        var plan = new DailyPlanCompiler().CompileJointRequest(new()
        {
            UseJointCalendar = true, StateHash = world.StateHash, GoalId = "goal.social.raise_friendships",
            ExecutionMode = "training_singleplayer", PlanDayClose = true, CompareOptionalLocalWork = scenario != "explicit",
            RankedEventCandidates = [row, visit], PrimaryCandidateIds = [visit.CandidateId]
        }, world, 600, 820, 100, ledger);
        var accepted = Assert.Single(plan.CandidateAudit.Where(a => a.Decision == "accepted"));
        Assert.Equal(deposit ? row.CandidateId : visit.CandidateId, accepted.CandidateId);
        Assert.Equal(deposit, accepted.Reasons.Contains("full_bag_before_visit_replan"));
        Assert.Equal(visit.CandidateId, Assert.Single(plan.PrimaryCandidateIds!));
        if (deposit) Assert.Equal(["move_to_tile", "transfer_material"], plan.Steps.Select(s => s.Kind));
    }
}
