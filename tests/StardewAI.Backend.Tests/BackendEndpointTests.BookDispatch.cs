using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Tests;
using StardewAI.Core.Training;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed partial class BackendEndpointTests
{
    [Fact]
    public async Task QueuedBookRechecksTradeClaimAtTheLiveBoundary()
    {
        var s = BookReadingMainlineTests.Books(12, 1, false);
        await CheckMaterialDispatch(s, "skills.read_books", "executor.read_book", 12, "(O)SkillBook_3");
    }

    [Theory]
    [InlineData(0, 450, "(O)388")]
    [InlineData(1, 100, "(O)709")]
    public async Task HousingDispatchRechecksThePaymentSource(int level, int count, string itemId)
    {
        var s = MarriageHouseMainlineTests.Supply(level, count);
        await CheckMaterialDispatch(s, "housing.advance_farmhouse", "executor.purchase_farmhouse_upgrade", 2, itemId);
    }

    [Theory]
    [InlineData("gift", "(O)24")]
    [InlineData("bouquet", "(O)458")]
    [InlineData("propose_marriage", "(O)460")]
    [InlineData("propose_roommate", "(O)808")]
    [InlineData("talk", "")]
    public async Task SocialDispatchRequestsCurrentSupplyOnlyForConsumption(string kind, string id)
    {
        // Simulate the already compiled terminal command, not relationship eligibility.
        var s = MarriageHouseMainlineTests.Supply(0, 1, firstItem: id.Length > 0 ? id : null);
        await CheckMaterialDispatch(s, "", "executor.social_interact", 2, id,
            [new() { Name = "social_action_kind", Value = kind }, new() { Name = "slot_index", Value = "2" },
                new() { Name = "qualified_item_id", Value = id }], kind != "talk");
    }

    [Theory]
    [InlineData("executor.place_cookout_kit", "(O)926", true)]
    [InlineData("executor.place_tent", "(O)TentKit", true)]
    [InlineData("executor.place_fence", "(O)322", true)]
    [InlineData("executor.place_flooring", "(O)328", true)]
    [InlineData("executor.place_furniture", "(F)1440", true)]
    [InlineData("executor.place_sign", "(BC)37", true)]
    [InlineData("executor.plant_grass", "(O)297", true)]
    [InlineData("executor.place_crab_pot", "(O)710", true)]
    [InlineData("executor.load_crab_pot_bait", "(O)685", true)]
    [InlineData("executor.collect_crab_pot", "(O)710", false)]
    [InlineData("executor.move_to_tile", "(O)710", false)]
    [InlineData("processing.crack_geode", "(O)535", true)]
    [InlineData("executor.crack_geode", "(O)535", true)]
    [InlineData("executor.sell_shop_item", "(O)24", true)]
    [InlineData("executor.ship_inventory_item_to_bin", "(O)24", true)]
    public async Task SlotDispatchReadsLatestReservationBeforeConsumption(string option, string id, bool guarded)
    {
        var s = MarriageHouseMainlineTests.Supply(0, 1, firstItem: id);
        static SmallModelActionParameter P(string name, string value) => new() { Name = name, Value = value };
        SmallModelActionParameter[] parameters = option switch
        {
            "processing.crack_geode" or "executor.crack_geode" =>
                [P("geode_slot_index", "2"), P("geode_qualified_item_id", id), P("geode_stack_before", "1"), P("geode_input_quality", "0")],
            "executor.place_crab_pot" or "executor.place_cookout_kit" or "executor.place_tent" or
                "executor.place_fence" or "executor.place_flooring" or "executor.place_furniture" or
                "executor.place_sign" or "executor.plant_grass" => [P("inventory_slot_index", "2"), P("qualified_item_id", id), P("inventory_stack_before", "1")],
            "executor.load_crab_pot_bait" => [P("inventory_slot_index", "2"), P("qualified_item_id", id), P("expected_stack_before", "1"), P("bait_quality", "0")],
            "executor.sell_shop_item" or "executor.ship_inventory_item_to_bin" =>
                [P("slot_index", "2"), P("qualified_item_id", id), P("quantity", "1")],
            _ => []
        };
        await CheckMaterialDispatch(s, "", option, 2, id, parameters, guarded);
    }

    [Theory]
    [InlineData("heal", "executor.consume_food")]
    [InlineData("lethal", "executor.consume_food")]
    [InlineData("energy", "executor.consume_food")]
    [InlineData("bomb", "executor.place_bomb")]
    [InlineData("stairs", "executor.place_staircase")]
    public async Task MiningDispatchGuardsExpandedAndParentCommands(string kind, string executor)
    {
        var (s, request, slot, id) = MiningReachDepthPlanningTests.SpendingFloor(kind, 1, false);
        var compiler = new ActionQueueCompiler();
        var action = request.Actions[0];
        var candidates = new CandidateOptionAvailabilityEvaluator().Evaluate(s,
            [new StardewAI.Contracts.Options.OptionAvailabilityCandidate { OptionId = action.OptionId, Parameters = action.Parameters }]);
        var plan = new DailyPlanCompiler().Compile(new EventCandidateRanker().Rank(new(), candidates), s.StateHash);
        foreach (var queue in new[] { compiler.Compile(request, s), compiler.Compile(plan, s) })
        {
            Assert.Equal("pending", queue.Status);
            var command = Assert.Single(queue.Items);
            var actual = BuildSlotRequest(command);
            Assert.Equal(executor, actual.OptionId);
            Assert.Equal(slot, kind == "bomb" ? actual.BombSlotIndex : actual.SlotIndex);
            await CheckMaterialDispatch(s, action.OptionId, command.OptionId, slot, id, compiled: command);
        }
    }

    [Theory]
    [InlineData("executor.use_rain_totem", "(O)681")]
    [InlineData("executor.use_treasure_totem", "(O)TreasureTotem")]
    [InlineData("executor.use_warp_totem", "(O)688")]
    public async Task TotemDispatchRechecksCalibrationSlot(string option, string itemId)
    {
        var s = MarriageHouseMainlineTests.Supply(0, 1, firstItem: itemId);
        var command = new ActionQueueItem
        {
            QueueItemId = "totem", Status = "pending", OptionId = option,
            NormalizedCommand = new()
            {
                OptionId = option, StateHash = s.StateHash,
                Parameters = [new() { Name = "inventory_slot_index", Value = "2" },
                    new() { Name = "qualified_item_id", Value = itemId },
                    new() { Name = "inventory_stack_before", Value = "1" }]
            }
        };
        var actual = BuildSlotRequest(command);
        Assert.Equal(option, actual.OptionId);
        Assert.Equal(2, actual.InventorySlotIndex);
        await CheckMaterialDispatch(s, "", option, 2, itemId, compiled: command);
    }

    [Theory]
    [InlineData("472", "executor.plant_seed")]
    [InlineData("770", "executor.plant_seed")]
    [InlineData("368", "executor.apply_fertilizer")]
    public async Task FarmInputDispatchChecksActualPacketAndReboundTail(string id, string executor)
    {
        var compiler = new ActionQueueCompiler();
        foreach (var after in new[] { false, true })
        {
            var s = TeacherLocalPlantingFixture.FarmInput(id, after ? 2 : 1);
            var available = new CandidateOptionAvailabilityEvaluator().Evaluate(s, ["farm.maintain_crops"], false);
            var plan = new DailyPlanCompiler().Compile(new EventCandidateRanker().Rank(new(), available), s.StateHash);
            var queue = compiler.Compile(plan, s);
            Assert.Equal("pending", queue.Status);
            var command = queue.Items[after ? 1 : 0];
            var actual = BuildSlotRequest(command);
            Assert.Equal(executor, actual.OptionId);
            Assert.Equal(2, id == "368" ? actual.SlotIndex : actual.InventorySlotIndex);
            if (id != "368") Assert.Equal(id, actual.SeedId);
            if (after) s = TeacherLocalPlantingFixture.FarmInput(id, 1, afterFirst: true);
            await CheckMaterialDispatch(s, "farm.maintain_crops", executor, 2, "(O)" + id, compiled: command);
        }
    }

    [Theory]
    [InlineData(false, 0, "(O)428")]
    [InlineData(false, 1, "(O)388")]
    [InlineData(true, 1, "(O)64")]
    [InlineData(true, 2, "(O)848")]
    public async Task WorkshopDispatchRechecksBothInputsAndNativeFee(bool forge, int slot, string id)
    {
        var s = forge ? ForgeMainlineTests.Snapshot() : TailoringMainlineTests.Snapshot();
        var root = JsonSerializer.SerializeToNode(s.State)!;
        var bag = root["player"]!["inventory"]!["value"]!.AsArray();
        void Add(int index, string item, int stack) => bag.Add(new JsonObject
        {
            ["qualified_item_id"] = item, ["quality"] = 0, ["slot_index"] = index, ["stack"] = stack,
            ["runtime_type"] = item.StartsWith("(W)") ? "StardewValley.Tools.MeleeWeapon" : "StardewValley.Object"
        });
        Add(0, forge ? "(W)4" : "(O)428", 1);
        Add(1, forge ? "(O)64" : "(O)388", 1);
        if (forge)
        {
            Add(2, "(O)848", 9);
            Add(3, "(O)848", 1);
            root["player"]!["forge"]!["value"]!["rows"]![0]!["shard_count_before"] = 10;
            root["player"]!["forge"]!["value"]!["shard_native_stacks"] = JsonSerializer.SerializeToNode(
                new[] { new { slot_index = 3, stack = 1 }, new { slot_index = 2, stack = 9 } });
        }
        root["farm"] = JsonSerializer.SerializeToNode(new { material_inventory_graph = new { status = "available",
            value = new { schema_version = "material_inventory_graph.v1", status = "available", player_id = 1234,
                inventory_nodes = new[] { new { node_id = "player:1234", inventory_kind = "player_inventory",
                    owner_player_id = 1234, supply_state = "available", actor_use_authorized = true, slots = bag } } } } });
        s.State = root.Deserialize<Dictionary<string, JsonElement>>()!;
        s.StateHash = SnapshotHash.ComputeStateHash(s.State);
        s.SaveId = new() { Status = "available", Value = "workshop" };
        s.PlayerId = new() { Status = "available", Value = "1234" };
        var intent = forge ? ForgeMainlineTests.Intent() :
            new StardewAI.Contracts.Options.OptionAvailabilityCandidate { OptionId = "tailoring.sew_item", ExplicitConfirmationGranted = true };
        var available = new CandidateOptionAvailabilityEvaluator().Evaluate(s, [intent], true);
        var plan = new DailyPlanCompiler().Compile(new EventCandidateRanker().Rank(new(), available), s.StateHash);
        var terminal = Assert.Single(new ActionQueueCompiler().Compile(plan, s).Items);
        var typed = BuildSlotRequest(terminal);
        Assert.Equal("inventory:0", typed.LeftSourceId);
        Assert.Equal("inventory:1", typed.RightSourceId);
        if (forge)
        {
            Assert.Equal(10, typed.ForgeShardCost);
            Assert.Equal(root["player"]!["forge"]!["value"]!["shard_native_stacks"]!.ToJsonString(),
                typed.ForgeShardStacksJson);
        }
        else Assert.Equal(1, typed.TailoringSpendRightCount);
        await CheckMaterialDispatch(s, intent.OptionId, terminal.OptionId, slot, id, compiled: terminal);
    }

    private static TrainingExecutionRequest BuildSlotRequest(ActionQueueItem command)
    {
        var method = typeof(LiveTrainingOptions).Assembly.GetType("Program", true)!
            .GetMethod("BuildExecutionRequest", BindingFlags.Static | BindingFlags.NonPublic)!;
        return (TrainingExecutionRequest)method.Invoke(null, [new LiveTrainingOptions(),
            JsonSerializer.SerializeToNode(command), command.NormalizedCommand.StateHash, "slot", command.OptionId])!;
    }

    private async Task CheckMaterialDispatch(SnapshotEnvelope s, string source, string option,
        int slot, string itemId, SmallModelActionParameter[]? parameters = null, bool guarded = true,
        ActionQueueItem? compiled = null)
    {
        var directory = Directory.CreateTempSubdirectory("material-dispatch-");
        try
        {
            var repo = new FileStrategyCommitmentRepository(directory.FullName);
            using var app = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            {
                services.RemoveAll<IStrategyCommitmentRepository>();
                services.AddSingleton<IStrategyCommitmentRepository>(repo);
            }));
            app.Services.GetRequiredService<StateStore>().Snapshots[s.StateHash] = s;
            var options = new LiveTrainingOptions { BackendUrl = "http://test" };
            using var transport = new LoadTransport(app.Server.CreateHandler(), options, s);
            using var client = new HttpClient(transport);
            var method = typeof(LiveTrainingOptions).Assembly.GetType("Program", true)!
                .GetMethod("ReadDispatchReadinessAsync", BindingFlags.Static | BindingFlags.NonPublic)!;
            var initial = repo.Get(s);
            var compiler = new ActionQueueCompiler();
            SmallModelPlanEnvelope? plan = null;
            string queueId = "slot";
            ActionQueueItem terminal;
            if (compiled is not null)
                terminal = compiled;
            else if (parameters is null)
            {
                var available = new CandidateOptionAvailabilityEvaluator().Evaluate(s, [source], false, initial);
                plan = new DailyPlanCompiler().Compile(new EventCandidateRanker().Rank(new(), available), s.StateHash);
                var queue = compiler.Compile(plan, s, initial);
                Assert.Equal("pending", queue.Status);
                queueId = queue.QueueId;
                terminal = Assert.Single(queue.Items, i => i.OptionId == option);
            }
            else
            {
                terminal = new ActionQueueItem
                {
                    OptionId = option, QueueItemId = "terminal", Status = "pending",
                    NormalizedCommand = new() { OptionId = option, StateHash = s.StateHash, Parameters = parameters }
                };
            }
            var item = JsonSerializer.SerializeToNode(terminal);
            async Task<bool?> Ready()
            {
                var result = await (Task<JsonObject?>)method.Invoke(null, [client, options, item, s.StateHash, queueId])!;
                return result?["ready"]?.GetValue<bool>();
            }
            if (!guarded)
            {
                Assert.Null(await Ready());
                Assert.Equal(0, transport.Checks);
                return;
            }
            Assert.True(await Ready());
            var held = repo.UpsertMaterial(s, new()
            {
                StateHash = s.StateHash, ExpectedLedgerRevision = initial.Revision, ReservationId = "held",
                SourceDecisionId = "other", GoalId = "other", Purpose = "trade",
                NodeId = "player:" + initial.PlayerId, SlotIndex = slot, QualifiedItemId = itemId, Quantity = 1
            });
            Assert.True(held.Accepted, string.Join(",", held.Errors));
            Assert.False(await Ready());
            if (plan is not null) Assert.Equal("blocked", compiler.Compile(plan, s, repo.Get(s)).Status);
            Assert.True(repo.CancelMaterial(s, "held", new()
            {
                StateHash = s.StateHash, ExpectedLedgerRevision = repo.Get(s).Revision, Reason = "release"
            }).Accepted);
            Assert.True(await Ready());
            Assert.Equal(3, transport.Checks);
            Assert.Equal(0, transport.Executions);
        }
        finally
        {
            foreach (var file in directory.GetFiles()) file.Delete();
            directory.Delete();
        }
    }
}
