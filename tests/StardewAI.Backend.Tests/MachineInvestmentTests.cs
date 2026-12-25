using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Tests;
using StardewAI.Core.Training;

namespace StardewAI.Backend.Tests;

public sealed partial class MachineInvestmentTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("machine-investment-");
    private const string Goal = "goal.economy.earn_money";

    public void Dispose()
    {
        foreach (var file in root.GetFiles()) file.Delete();
        root.Delete();
    }

    private static SnapshotEnvelope Keg(int beans, int extra = 0, bool wheat = false, int placed = 0)
    {
        var id = wheat ? "262" : "433";
        var s = MachineCraftingMainlineTests.Snapshot(2, true, beans, processMinutes: 120, placedMachineCount: placed,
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
        var s = NextMorning(clock, beans);
        Assert.Equal(net, Profit(s, new FileStrategyCommitmentRepository(root.FullName)));
    }

    private static SnapshotEnvelope NextMorning(int clock, int beans, int placed = 0, int days = 1)
    {
        var s = Keg(beans, placed: placed);
        var time = JsonSerializer.SerializeToNode(s.State["time"])!;
        time["time"]!["value"] = clock;
        s.State["time"] = JsonSerializer.SerializeToElement(time);
        var farm = JsonSerializer.SerializeToNode(s.State["farm"])!;
        farm["crops"]!["value"] = JsonSerializer.SerializeToNode(new[] { new {
            harvest_item_id = "433", harvest_item_qualified_id = "(O)433", harvest_min_stack = 4,
            days_until_next_harvest_if_watered = days, regrow_days = 2 } });
        s.State["farm"] = JsonSerializer.SerializeToElement(farm);
        s.StateHash = SnapshotHash.ComputeStateHash(s.State);
        return s;
    }

    [Theory]
    [InlineData(30, 0, 0, 1450, 1550)]
    [InlineData(35, 5, 0, 1450, 1550)]
    [InlineData(35, 0, 0, 1250, 1550)]
    [InlineData(50, 0, 0, 650, 1550)]
    [InlineData(65, 0, 0, 600, 1550)]
    [InlineData(80, 0, 1, 1050, 1550)]
    [InlineData(90, 0, 2, 1450, 1550)]
    [InlineData(120, 0, 3, 1450, 1550)]
    [InlineData(25, 0, 0, 0, 0)]
    [InlineData(50, 0, 1, 0, 0, 710)]
    [InlineData(50, 0, 1, 1450, 1550, 720)]
    public void MorningDeadlineRetainsUsefulCraftDecisionsAcrossTheDay(
        int beans, int reserved, int placed, int first, int last, int busy = 0)
    {
        var repo = new FileStrategyCommitmentRepository(root.FullName);
        var offers = new List<(int Clock, int Net)>();
        for (var elapsed = 0; elapsed < 1200; elapsed += 10)
        {
            var clock = GameClockBudgetPolicy.AddClockMinutes(600, elapsed);
            var s = NextMorning(clock, beans, placed);
            if (busy > 0)
            {
                var farm = JsonSerializer.SerializeToNode(s.State["farm"])!;
                farm["machines"]!["value"]![0]!["minutes_until_ready"] = Math.Max(0, busy - elapsed);
                s.State["farm"] = JsonSerializer.SerializeToElement(farm);
                s.StateHash = SnapshotHash.ComputeStateHash(s.State);
            }
            // Independent decisions: a prior test purchase must not create today's intent.
            s.SaveId = new() { Status = "available", Value = "window-" + clock };
            if (reserved > 0) Reserve(repo, s, 4, reserved);
            if (Profit(s, repo) is int net) offers.Add((clock, net));
        }

        Assert.Equal(first, offers.FirstOrDefault().Clock);
        Assert.Equal(last, offers.LastOrDefault().Clock);
        Assert.Equal(first == 0 ? 0 : 1 + GameClockBudgetPolicy.ClockMinutesBetween(first, last) / 10,
            offers.Count);
        foreach (var (clock, net) in offers)
        {
            var starts = 1 + GameClockBudgetPolicy.ClockMinutesBetween(clock, 2550) / 120;
            var existing = Math.Min(starts, 1 + (1190 - busy) / 120);
            var extra = Math.Min(starts, (beans - reserved) / 5 - placed * existing);
            Assert.Equal(75 * extra - 390, net);
            Assert.True(net > 0);
        }
    }

    [Theory]
    [InlineData("262", false, false)]
    [InlineData("262", true, false)]
    [InlineData("262", false, true)]
    [InlineData("304", false, false)]
    [InlineData("304", true, false)]
    public void LongRecipeCannotEraseAnotherInputsInvestmentWindow(string id, bool reserved, bool reverse)
    {
        var repo = new FileStrategyCommitmentRepository(root.FullName);
        var offers = new List<int>();
        for (var elapsed = 0; elapsed < 1200; elapsed += 10)
        {
            var clock = GameClockBudgetPolicy.AddClockMinutes(600, elapsed);
            var s = NextMorning(clock, 30);
            s.SaveId = new() { Status = "available", Value = "mix-" + clock };
            AddLongRecipe(s, id, reverse);
            if (reserved) Reserve(repo, s, 5, 1);
            if (Profit(s, repo) is not int net) continue;
            Assert.Equal(60, net);
            offers.Add(clock);
        }
        Assert.Equal(new[] { 1450, 1500, 1510, 1520, 1530, 1540, 1550 }, offers);
    }

    private static void AddLongRecipe(SnapshotEnvelope s, string id, bool reverse)
    {
        var player = JsonSerializer.SerializeToNode(s.State["player"])!;
        var farm = JsonSerializer.SerializeToNode(s.State["farm"])!;
        var recipe = player["machine_crafting"]!["value"]!["rows"]![0]!;
        var inputs = recipe["potential_loadable_inputs"]!.AsArray();
        var rules = recipe["output_machine_data"]!["output_rules"]!.AsArray();
        rules.Clear();
        foreach (var (item, count, product, duration) in new[] {
            ("433", 5, "395", 120), ("262", 1, "346", 1750), ("304", 1, "303", 2250) })
        {
            rules.Add(JsonSerializer.SerializeToNode(new {
                minutes_until_ready = duration,
                triggers = new[] { new { trigger = "ItemPlacedInMachine", required_item_id = "(O)" + item,
                    required_count = count } },
                output_item = new { item_id = product, qualified_item_id = "(O)" + product }
            }));
            if (item != id) continue;
            var source = JsonSerializer.SerializeToNode(new { slot_index = 5, item_id = item,
                qualified_item_id = "(O)" + item, stack = 1, quality = 0, is_empty = false, maximum_stack_size = 999 })!;
            player["inventory"]!["value"]![5] = source;
            farm["material_inventory_graph"]!["value"]!["inventory_nodes"]![0]!["slots"]![5] = source.DeepClone();
            var price = item == "262" ? 200 : 300;
            inputs.Insert(reverse ? 0 : 1, JsonSerializer.SerializeToNode(new {
                slot_index = 5, item_id = item, qualified_item_id = "(O)" + item, stack = 1,
                quality = 0, unit_sale_price = 25, sell_to_store_price = 25,
                accepting_contexts = new[] { new { location_id = "Farm", predicted_output = new {
                    status = "available", effective_minutes_until_ready = duration, required_count = count,
                    sale_price = price, sell_to_store_price = price, stack = 1,
                    item = new { item_id = product, qualified_item_id = "(O)" + product } } } }
            }));
        }
        recipe["potential_loadable_input_count"] = inputs.Count;
        s.State["farm"] = JsonSerializer.SerializeToElement(farm);
        s.State["player"] = JsonSerializer.SerializeToElement(player);
        s.StateHash = SnapshotHash.ComputeStateHash(s.State);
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
