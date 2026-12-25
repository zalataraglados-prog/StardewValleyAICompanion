using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;

namespace StardewAI.Backend.Tests;

public sealed partial class MachineInvestmentTests
{
    private static SnapshotEnvelope OrderFrame(int collected, int donated, bool carry, string second = "DonateObjective",
        string state = "InProgress", bool reverse = false, bool fail = false, bool match = true)
    {
        var s = Keg(5);
        var player = JsonSerializer.SerializeToNode(s.State["player"])!;
        var farm = JsonSerializer.SerializeToNode(s.State["farm"])!;
        var recipe = player["machine_crafting"]!["value"]!["rows"]![0]!;
        var output = recipe["potential_loadable_inputs"]![0]!["accepting_contexts"]![0]!["predicted_output"]!;
        output["effective_minutes_until_ready"] = 6000;
        output["additional_consumed_item_count"] = 0;
        output["training_eligibility_status"] = "exact_current_snapshot_probe_supported";
        output["output_context_tags"] = new JsonArray("artisan_good", match ? "id_o_395" : "other");
        var slots = player["inventory"]!["value"]!.AsArray();
        if (collected > donated)
            slots[5] = JsonSerializer.SerializeToNode(new { slot_index = 5, item_id = "395", qualified_item_id = "(O)395",
                quality = 0, stack = collected - donated, maximum_stack_size = 999, is_empty = false });
        farm["material_inventory_graph"]!["value"]!["inventory_nodes"]![0]!["slots"] = slots.DeepClone();
        s.State["farm"] = JsonSerializer.SerializeToElement(farm);
        s.State["player"] = JsonSerializer.SerializeToElement(player);
        object Objective(string type, int count) => new
        {
            runtime_type = type, current_count = count, max_count = 12, complete = count == 12,
            fail_on_completion = fail, per_type_fields = new
            {
                available = true, acceptable_context_tag_sets = new[] { "artisan_good, id_o_395" }
            }
        };
        var objectives = new[] { Objective("CollectObjective", collected), Objective(second, donated) };
        if (reverse) Array.Reverse(objectives);
        s.State["quests"] = JsonSerializer.SerializeToElement(new { special_orders = new { status = "available",
            value = new[] { new { quest_key = "TwoParts", quest_state = state, objectives } } } });
        if (carry) CarrySpare(s, 10, 1);
        s.StateHash = SnapshotHash.ComputeStateHash(s.State);
        return s;
    }

    [Theory]
    [InlineData(false, 0, "DonateObjective")]
    [InlineData(true, 0, "DonateObjective")]
    [InlineData(false, 11, "DonateObjective")]
    [InlineData(true, 11, "DonateObjective")]
    [InlineData(false, 11, "DeliverObjective")]
    [InlineData(true, 0, "GiftObjective")]
    [InlineData(false, 0, "FishObjective")]
    [InlineData(false, 0, "")]
    [InlineData(false, 12, "DonateObjective")]
    public void OrderHandoverCannotAuthorizeCollectionCapacity(bool carry, int donated, string second)
    {
        var s = OrderFrame(12, donated, carry, second);
        AssertNoOrderCapacity(s);
    }

    [Theory]
    [InlineData("Complete", false, true)]
    [InlineData("Failed", false, true)]
    [InlineData("", false, true)]
    [InlineData("InProgress", true, true)]
    [InlineData("InProgress", false, false)]
    public void OrderCollectionRequiresActivePositiveMatchingEvidence(string state, bool fail, bool match) =>
        AssertNoOrderCapacity(OrderFrame(11, 0, false, state: state, fail: fail, match: match));

    private void AssertNoOrderCapacity(SnapshotEnvelope s)
    {
        var repo = new FileStrategyCommitmentRepository(root.FullName);
        var available = new CandidateOptionAvailabilityEvaluator().Evaluate(s, OrderOptions, commitmentLedger: repo.Get(s));
        var ranked = new EventCandidateRanker().Rank(new(), available, Goal);
        Assert.DoesNotContain(ranked, row => row.Kind is "craft_machine_item" or "place_machine_item");
    }

    private static string[] OrderOptions =>
        GrandpaDirectionCatalog.Entries.Single(row => row.DirectionId == "earn_money").PermittedOptionIds;

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void OrderCollectionKeepsOnlyItsLiveObjectiveAndRechecksTheOriginalIndex(bool carry, bool reverse)
    {
        var s = OrderFrame(11, 0, carry, reverse: reverse);
        var repo = new FileStrategyCommitmentRepository(root.FullName);
        var evaluator = new CandidateOptionAvailabilityEvaluator();
        var available = evaluator.Evaluate(s, OrderOptions, commitmentLedger: repo.Get(s));
        var ranked = new EventCandidateRanker().Rank(new(), available, Goal);
        var plan = new DailyPlanCompiler().Compile(ranked, s.StateHash, Goal);
        var bound = MachineSupportIntentPlanBinder.Bind(plan, s, repo);
        Assert.NotNull(bound);
        Assert.True(bound.Accepted, string.Join(",", bound.Errors));
        var fresh = repo.Get(s);
        var intent = Assert.Single(fresh.MachineSupportIntents);
        Assert.Equal("machine_capacity_active_collection_task", intent.SupportKind);
        Assert.Equal(JsonSerializer.Serialize(new[] { "special_order:TwoParts:objective:" + (reverse ? 1 : 0) }),
            intent.TaskSourcesJson);
        var queue = new ActionQueueCompiler().Compile(plan, s, fresh);
        Assert.Equal("pending", queue.Status);
        var item = Assert.Single(queue.Items);
        Assert.Equal(carry ? "executor.place_machine" : "executor.craft_machine_item", item.OptionId);
        Assert.True(new ActionQueueDispatchReadinessService().Evaluate(queue, item, fresh, s.StateHash).Ready);

        // Same source key and index, but the matching objective at that index is now a delivery.
        var drift = OrderFrame(12, 0, true, reverse: !reverse);
        var stale = repo.Get(drift);
        var next = evaluator.Evaluate(drift, OrderOptions, commitmentLedger: stale);
        Assert.DoesNotContain(new EventCandidateRanker().Rank(new(), next, Goal),
            row => row.Kind is "craft_machine_item" or "place_machine_item");
        var rebound = repo.UpsertMachineSupport(drift, new()
        {
            StateHash = drift.StateHash, ExpectedLedgerRevision = stale.Revision, IntentId = intent.IntentId,
            SourceDecisionId = "stale", Stage = MachineSupportIntentStages.PlacementBound,
            QualifiedItemId = intent.QualifiedItemId, ItemId = intent.ItemId,
            TargetLocationId = "FarmHouse", TargetTileX = 7, TargetTileY = 5
        });
        Assert.False(rebound.Accepted);
        Assert.Contains("machine_support_task_demand_drifted", rebound.Errors);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public void OrderInputCannotInheritAnUnrelatedObjectiveAtTheBoundIndex(bool changed, bool matches)
    {
        var s = Placed(1500, -1, false);
        s.State["quests"] = OrderFrame(changed ? 12 : 11, 0, false, reverse: changed).State["quests"];
        var farm = JsonSerializer.SerializeToNode(s.State["farm"])!;
        var load = farm["machines"]!["value"]![0]!["loadable_inputs"]![0]!;
        load["predicted_output"]!["output_context_tags"] = new JsonArray("artisan_good", matches ? "id_o_395" : "other");
        s.State["farm"] = JsonSerializer.SerializeToElement(farm);
        s.StateHash = SnapshotHash.ComputeStateHash(s.State);
        const string sources = "[\"special_order:TwoParts:objective:0\"]";
        var ledger = new StrategyCommitmentLedger
        {
            LedgerId = "order", Revision = 1, SourceStateHash = s.StateHash,
            MachineSupportIntents = [new()
            {
                IntentId = "order-keg", Revision = 1, Status = StrategyCommitmentStatuses.Active,
                Stage = MachineSupportIntentStages.PlacementBound, GoalId = Goal, SourceStateHash = s.StateHash,
                QualifiedItemId = "(BC)12", ItemId = "12", DemandClass = "priority_task_requirement",
                SupportKind = "machine_capacity_active_collection_task", EvidenceStatus = sources, TaskSourcesJson = sources,
                SupportScore = 0.12, RequiredAdditionalMachineCount = 1,
                TargetLocationId = "Farm", TargetTileX = 64, TargetTileY = 15
            }]
        };
        var options = new CandidateOptionAvailabilityEvaluator().Evaluate(s, ["farm.process_machines"],
            includeExecutorCalibrationOptions: true, commitmentLedger: ledger);
        var input = Assert.Single(options.Options[0].EventCandidates.Where(row => row.Kind == "load_machine_input_tile"));
        Assert.True(input.Available, string.Join(",", input.BlockReasons));
        Assert.Equal(!changed && matches, input.Parameters.Any(p =>
            p.Name == "machine_support_intent_id" && p.Value == "order-keg"));
    }

    [Fact]
    public void OrderHandoverDoesNotSuppressIndependentProfitableProduction()
    {
        var s = NextMorning(1450, 30);
        s.State["quests"] = OrderFrame(12, 0, false).State["quests"];
        var player = JsonSerializer.SerializeToNode(s.State["player"])!;
        var recipe = player["machine_crafting"]!["value"]!["rows"]![0]!;
        var output = recipe["potential_loadable_inputs"]![0]!["accepting_contexts"]![0]!["predicted_output"]!;
        output["additional_consumed_item_count"] = 0;
        output["training_eligibility_status"] = "exact_current_snapshot_probe_supported";
        output["output_context_tags"] = new JsonArray("artisan_good", "id_o_395");
        s.State["player"] = JsonSerializer.SerializeToElement(player);
        s.StateHash = SnapshotHash.ComputeStateHash(s.State);
        Assert.Equal(60, Profit(s, new FileStrategyCommitmentRepository(root.FullName)));
    }
}
