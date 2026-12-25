using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Tests;
using StardewAI.Core.Training;

namespace StardewAI.Backend.Tests;

public sealed class MachineInvestmentTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("machine-investment-");
    private const string Goal = "goal.economy.earn_money";

    public void Dispose()
    {
        foreach (var file in root.GetFiles()) file.Delete();
        root.Delete();
    }

    private static SnapshotEnvelope Keg(int beans, int extra = 0, bool wheat = false)
    {
        var id = wheat ? "262" : "433";
        var s = MachineCraftingMainlineTests.Snapshot(2, true, beans, processMinutes: 120,
            inputItemId: id, inputQualifiedId: "(O)" + id, predictedOutputItemId: wheat ? "346" : "395",
            predictedOutputQualifiedId: wheat ? "(O)346" : "(O)395");
        var player = JsonSerializer.SerializeToNode(s.State["player"])!;
        var farm = JsonSerializer.SerializeToNode(s.State["farm"])!;
        var slots = player["inventory"]!["value"]!.AsArray();
        slots.Clear();
        var recipe = player["machine_crafting"]!["value"]!["rows"]![0]!;
        var ingredients = recipe["ingredient_rows"]!.AsArray();
        ingredients.Clear();
        foreach (var (item, amount, value) in new[] { ("388", 30, 2), ("334", 1, 60), ("335", 1, 120), ("725", 1, 150) })
        {
            var slot = slots.Count;
            Add(item, amount);
            ingredients.Add(JsonSerializer.SerializeToNode(new
            {
                requirement_id_or_category = item, required_count = amount, satisfied = true,
                available_count_before_this_ingredient = amount, reverse_slot_consumption_plan = new[]
                {
                    new { slot_index = slot, qualified_item_id = "(O)" + item, amount, unit_sale_price = value,
                        total_sale_value = value * amount, sell_to_store_price = value }
                }
            }));
        }
        var inputs = recipe["potential_loadable_inputs"]!.AsArray();
        var template = inputs[0]!;
        inputs.Clear();
        AddInput(beans, 0);
        if (extra > 0) AddInput(extra, 2);
        Add("390", 2);
        recipe["potential_loadable_input_count"] = inputs.Count;
        farm["material_inventory_graph"]!["value"]!["inventory_nodes"]![0]!["slots"] = slots.DeepClone();
        player["inventory_capacity"]!["value"]!["occupied_stacks"] = slots.Count;
        s.State["farm"] = JsonSerializer.SerializeToElement(farm);
        s.State["player"] = JsonSerializer.SerializeToElement(player);
        s.SaveId = new() { Status = "available", Value = "keg" };
        s.PlayerId = new() { Status = "available", Value = "123" };
        s.StateHash = SnapshotHash.ComputeStateHash(s.State);
        return s;

        void Add(string item, int amount, int grade = 0) => slots.Add(JsonSerializer.SerializeToNode(new
        {
            slot_index = slots.Count, item_id = item, qualified_item_id = "(O)" + item, stack = amount,
            quality = grade, maximum_stack_size = 999, is_empty = false
        }));

        void AddInput(int amount, int grade)
        {
            var input = template.DeepClone();
            input["slot_index"] = slots.Count;
            input["stack"] = amount;
            input["quality"] = grade;
            input["sell_to_store_price"] = 15;
            input["unit_sale_price"] = 15;
            var output = input["accepting_contexts"]![0]!["predicted_output"]!;
            output["required_count"] = wheat ? 1 : 5;
            output["sale_price"] = wheat ? 200 : 150;
            output["sell_to_store_price"] = wheat ? 200 : 150;
            inputs.Add(input);
            Add(id, amount, grade);
        }
    }

    private static void Reserve(FileStrategyCommitmentRepository repo, SnapshotEnvelope s, int slot, int quantity,
        string id = "held", string node = "player:123")
    {
        var result = repo.UpsertMaterial(s, new()
        {
            StateHash = s.StateHash, ExpectedLedgerRevision = repo.Get(s).Revision, ReservationId = id,
            SourceDecisionId = "separate", GoalId = "other", Purpose = "future", NodeId = node,
            SlotIndex = slot, Quantity = quantity,
            QualifiedItemId = s.State["player"].GetProperty("inventory").GetProperty("value")[slot]
                .GetProperty("qualified_item_id").GetString()!
        });
        Assert.True(result.Accepted, string.Join(",", result.Errors));
    }

    private static int? Profit(SnapshotEnvelope s, FileStrategyCommitmentRepository repo)
    {
        var ledger = repo.Get(s);
        var options = new CandidateOptionAvailabilityEvaluator().Evaluate(s,
            ["farm.establish_supported_machine_capacity"], commitmentLedger: ledger);
        var ranked = new EventCandidateRanker().Rank(new(), options, Goal);
        var plan = new DailyPlanCompiler().Compile(ranked, s.StateHash, Goal);
        if (plan.Steps.Length == 0) return null;
        var bound = MachineSupportIntentPlanBinder.Bind(plan, s, repo);
        Assert.NotNull(bound);
        Assert.True(bound.Accepted, string.Join(",", bound.Errors));
        var fresh = repo.Get(s);
        var queue = new ActionQueueCompiler().Compile(plan, s, fresh);
        Assert.Equal("pending", queue.Status);
        var item = Assert.Single(queue.Items);
        Assert.Equal("executor.craft_machine_item", item.OptionId);
        Assert.True(new ActionQueueDispatchReadinessService().Evaluate(queue, item, fresh, s.StateHash).Ready);
        return int.Parse(item.NormalizedCommand.Parameters.Single(p => p.Name == "goal_support_net_benefit").Value);
    }

    [Theory]
    [InlineData(30, 0, 4, 0, 60)]
    [InlineData(30, 0, 4, 1, null)]
    [InlineData(30, 0, 4, 5, null)]
    [InlineData(30, 0, 4, 30, null)]
    [InlineData(35, 0, 4, 5, 60)]
    [InlineData(30, 0, 5, 1, 60)]
    [InlineData(30, 0, 0, 1, null)]
    [InlineData(29, 6, 4, 1, 60)]
    [InlineData(29, 6, 5, 2, null)]
    [InlineData(3, 0, 4, 0, 165, true)]
    [InlineData(3, 0, 4, 1, null, true)]
    public void PriceOnlyUncommittedBatches(int stock, int extra, int slot, int quantity, int? expected, bool wheat = false)
    {
        var s = Keg(stock, extra, wheat);
        var repo = new FileStrategyCommitmentRepository(root.FullName);
        if (quantity > 0) Reserve(repo, s, slot, quantity);
        Assert.Equal(expected, Profit(s, repo));
    }

    [Theory]
    [InlineData(2030, 30, null)]
    [InlineData(1600, 40, null)]
    [InlineData(1550, 40, 60)]
    [InlineData(600, 65, 360)]
    public void NextMorningCraftOnlyCreditsManualReloads(int clock, int beans, int? net)
    {
        var s = Keg(beans);
        var time = JsonSerializer.SerializeToNode(s.State["time"])!;
        time["time"]!["value"] = clock;
        s.State["time"] = JsonSerializer.SerializeToElement(time);
        var farm = JsonSerializer.SerializeToNode(s.State["farm"])!;
        farm["crops"]!["value"] = JsonSerializer.SerializeToNode(new[] { new {
            harvest_item_id = "433", harvest_item_qualified_id = "(O)433", harvest_min_stack = 4,
            days_until_next_harvest_if_watered = 1, regrow_days = 2 } });
        s.State["farm"] = JsonSerializer.SerializeToElement(farm);
        s.StateHash = SnapshotHash.ComputeStateHash(s.State);
        Assert.Equal(net, Profit(s, new FileStrategyCommitmentRepository(root.FullName)));
    }

    [Fact]
    public void ChestReservationDoesNotDeductTheSameSlotOnThePlayer()
    {
        var s = Keg(30);
        var farm = JsonSerializer.SerializeToNode(s.State["farm"])!;
        var nodes = farm["material_inventory_graph"]!["value"]!["inventory_nodes"]!.AsArray();
        var chest = nodes[0]!.DeepClone();
        chest["node_id"] = "chest:other";
        chest["inventory_kind"] = "chest";
        nodes.Add(chest);
        s.State["farm"] = JsonSerializer.SerializeToElement(farm);
        s.StateHash = SnapshotHash.ComputeStateHash(s.State);
        var repo = new FileStrategyCommitmentRepository(root.FullName);
        Reserve(repo, s, 4, 30, node: "chest:other");
        Assert.Equal(60, Profit(s, repo));
    }

    [Theory]
    [InlineData("quality")]
    [InlineData("stack")]
    [InlineData("duplicate")]
    [InlineData("unbound")]
    public void StaleOrAmbiguousInputCannotFundCraft(string drift)
    {
        var s = Keg(35);
        var player = JsonSerializer.SerializeToNode(s.State["player"])!;
        var rows = player["machine_crafting"]!["value"]!["rows"]![0]!["potential_loadable_inputs"]!.AsArray();
        if (drift == "duplicate") rows.Add(rows[0]!.DeepClone());
        if (drift == "unbound") rows[0]!.AsObject().Remove("slot_index");
        if (drift == "quality") rows[0]!["quality"] = 2;
        if (drift == "stack") rows[0]!["stack"] = 40;
        s.State["player"] = JsonSerializer.SerializeToElement(player);
        s.StateHash = SnapshotHash.ComputeStateHash(s.State);
        var repo = new FileStrategyCommitmentRepository(root.FullName);
        Reserve(repo, s, 4, 5);
        Assert.Null(Profit(s, repo));
    }

    [Fact]
    public void BoundCraftCannotReuseAStaleBacklogQuote()
    {
        var s = Keg(30);
        var repo = new FileStrategyCommitmentRepository(root.FullName);
        var options = new CandidateOptionAvailabilityEvaluator().Evaluate(s,
            ["farm.establish_supported_machine_capacity"], commitmentLedger: repo.Get(s));
        var ranked = new EventCandidateRanker().Rank(new(), options, Goal);
        var plan = new DailyPlanCompiler().Compile(ranked, s.StateHash, Goal);
        Assert.True(MachineSupportIntentPlanBinder.Bind(plan, s, repo)!.Accepted);
        var compiler = new ActionQueueCompiler();
        var queued = compiler.Compile(plan, s, repo.Get(s));
        Assert.Equal("pending", queued.Status);
        Reserve(repo, s, 4, 1);
        var changed = repo.Get(s);
        Assert.Equal("blocked", compiler.Compile(plan, s, changed).Status);
        Assert.False(new ActionQueueDispatchReadinessService()
            .Evaluate(queued, Assert.Single(queued.Items), changed, s.StateHash).Ready);
    }

    [Fact]
    public void ReleasingOneOfTwoClaimsRestoresTheSixthBatch()
    {
        var s = Keg(35);
        var repo = new FileStrategyCommitmentRepository(root.FullName);
        Reserve(repo, s, 4, 5);
        Reserve(repo, s, 4, 1, "second");
        Assert.Null(Profit(s, repo));
        Assert.True(repo.CancelMaterial(s, "second", new()
        {
            StateHash = s.StateHash, ExpectedLedgerRevision = repo.Get(s).Revision, Reason = "release"
        }).Accepted);
        Assert.Equal(60, Profit(s, repo));
    }
}
