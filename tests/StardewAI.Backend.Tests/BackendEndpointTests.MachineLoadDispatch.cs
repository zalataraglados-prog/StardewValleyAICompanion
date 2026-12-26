using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Tests;
using StardewAI.Core.Training;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed partial class BackendEndpointTests
{
    public static IEnumerable<object[]> MachineLoadCases =>
        from option in new[] { "farm.load_supported_machine_input", "farm.establish_supported_machine_capacity", "farm.process_machines" }
        from coffee in new[] { true, false }
        from change in new[] { "late", "drift", "completed", "free", "exact", "stone", "short", "all", "legacy", "legacy-late" }
        where option == "farm.process_machines" ? change is not ("drift" or "completed") : change is not ("legacy" or "legacy-late")
        select new object[] { option, coffee, change };

    private static SnapshotEnvelope LoadSource(bool coffee, int remaining = -1)
    {
        var family = coffee
            ? new MachineFamilyMainlineTests.MachineFamily("Keg", "(BC)12", "433", "(O)433", "395", "(O)395", 15, 150, 120)
            : new MachineFamilyMainlineTests.MachineFamily("Keg", "(BC)12", "262", "(O)262", "346", "(O)346", 15, 200, 1750);
        var state = JsonNode.Parse(MachineFamilyMainlineTests.MaterialGraphSnapshot(family))!;
        var machines = state["farm"]!["machines"]!["value"]!.AsArray();
        machines.RemoveAt(0);
        var machine = machines[0]!;
        machine["tile_x"] = 64;
        machine["minutes_until_ready"] = remaining;
        var input = machine["loadable_inputs"]![0]!;
        var count = coffee ? 5 : 1;
        input["predicted_output"]!["required_count"] = count;
        input["stack"] = 2 * count;
        var slots = state["farm"]!["material_inventory_graph"]!["value"]!["inventory_nodes"]![0]!["slots"]!.AsArray();
        slots[0]!["stack"] = 2 * count;
        slots.Add(JsonSerializer.SerializeToNode(new { slot_index = 1, qualified_item_id = "(O)390", stack = 1 }));
        var inventory = state["player"]!["inventory"]!["value"]!;
        inventory[0]!["stack"] = 2 * count;
        inventory[1] = JsonSerializer.SerializeToNode(new { slot_index = 1, item_id = "390", qualified_item_id = "(O)390", stack = 1, is_empty = false });
        var s = MachineFamilyMainlineTests.Snapshot(state.ToJsonString());
        s.SaveId = new() { Status = "available", Value = "machine-load" };
        s.PlayerId = new() { Status = "available", Value = "123" };
        s.InGameTime = new() { Status = "available", Value = 900 };
        return s;
    }
    [Theory]
    [InlineData("executor.collect_machine_output")]
    [InlineData("executor.forge_item")]
    [InlineData("executor.tailor_item")]
    public async Task ObjectTrapDispatchReadsFreshStandForOldCommand(string optionId)
    {
        var s = MachineFamilyMainlineTests.Furnaces(5, 1);
        var item = LocalDispatchItem(s.StateHash, optionId);
        item.NormalizedCommand.OptionId = optionId;
        var player = JsonNode.Parse(s.State["player"].GetRawText())!;
        var x = player["tile_x"]!["value"]!.GetValue<int>();
        var y = player["tile_y"]!["value"]!.GetValue<int>();
        var machine = optionId == "executor.collect_machine_output";
        item.NormalizedCommand.Parameters =
        [
            Parameter(machine ? "target_tile_x" : "interaction_tile_x", (x + 1).ToString()),
            Parameter(machine ? "target_tile_y" : "interaction_tile_y", y.ToString()),
            optionId switch
            {
                "executor.forge_item" => Parameter("forge_source_kind", "mini_forge"),
                "executor.tailor_item" => Parameter("tailoring_source_kind", "placed_sewing_machine"),
                _ => Parameter("target_location", "Farm")
            }
        ];
        player["object_trap_recovery"] = JsonSerializer.SerializeToNode(new
        {
            status = "available", value = new
            {
                location_id = "Farm", player_tile_x = x, player_tile_y = y,
                trapped_by_four_non_passable_objects = true,
                adjacent_objects = new[] { (x, y - 1), (x + 1, y), (x, y + 1), (x - 1, y) }.Select(t => new
                {
                    tile_x = t.Item1, tile_y = t.Item2, object_present = true, object_passable = false,
                    native_null_tool_branch_reachable = true, object_type = "Crafting"
                })
            }
        });
        s.State["player"] = JsonSerializer.SerializeToElement(player);
        s.StateHash = SnapshotHash.ComputeStateHash(s.State);
        using var app = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<IStrategyCommitmentRepository>();
            services.AddSingleton<IStrategyCommitmentRepository>(new InMemoryStrategyCommitmentRepository());
        }));
        app.Services.GetRequiredService<StateStore>().Snapshots[s.StateHash] = s;
        var live = new LiveTrainingOptions { BackendUrl = "http://test" };
        using var transport = new LoadTransport(app.Server.CreateHandler(), live, s);
        using var client = new HttpClient(transport);
        var method = typeof(LiveTrainingOptions).Assembly.GetType("Program", true)!
            .GetMethod("ReadDispatchReadinessAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        var result = await (Task<JsonObject?>)method.Invoke(null,
            [client, live, JsonSerializer.SerializeToNode(item), s.StateHash, "local-queue"])!;
        Assert.Equal(1, transport.Checks);
        Assert.False(result!["ready"]!.GetValue<bool>());
        Assert.Equal("destructive_object_trap_preamble_blocked", result["blocking_reasons"]![0]!.GetValue<string>());
        Assert.Equal(0, transport.Executions);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task MachineLoadDispatchRechecksActualRemainingSupplyWithoutALedgerEdit(int slot)
    {
        var s = MachineFamilyMainlineTests.Furnaces(11, 3);
        var dir = Directory.CreateTempSubdirectory("machine-consumables-");
        try
        {
            var repo = new FileStrategyCommitmentRepository(dir.FullName);
            var held = repo.UpsertMaterial(s, new()
            {
                StateHash = s.StateHash, ExpectedLedgerRevision = repo.Get(s).Revision,
                ReservationId = "reserved", SourceDecisionId = "elsewhere", GoalId = "goal.other",
                NodeId = "player:123", SlotIndex = slot, QualifiedItemId = slot == 0 ? "(O)380" : "(O)382",
                Quantity = 1, Purpose = "other work"
            });
            Assert.True(held.Accepted, string.Join(",", held.Errors));
            var ledger = repo.Get(s);
            var evaluator = new CandidateOptionAvailabilityEvaluator();
            var options = evaluator.Evaluate(s, ["farm.process_machines"], true, commitmentLedger: ledger);
            var ranked = new EventCandidateRanker().Rank(new(), options);
            var queue = new ActionQueueCompiler().Compile(new DailyPlanCompiler().Compile(ranked, s.StateHash), s, ledger);
            Assert.Equal("pending", queue.Status);
            Assert.Equal(2, queue.Items.Count(i => i.OptionId == "executor.load_machine_input"));
            var load = Assert.Single(queue.Items.Where(i => i.OptionId == "executor.load_machine_input" &&
                i.NormalizedCommand.Parameters.Any(p => p.Name == "target_tile_x" && p.Value == "65")));
            using var app = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            {
                services.RemoveAll<IStrategyCommitmentRepository>();
                services.AddSingleton<IStrategyCommitmentRepository>(repo);
            }));
            var live = new LiveTrainingOptions { BackendUrl = "http://test" };
            using var transport = new LoadTransport(app.Server.CreateHandler(), live, s);
            using var client = new HttpClient(transport);
            var method = typeof(LiveTrainingOptions).Assembly.GetType("Program", true)!
                .GetMethod("ReadDispatchReadinessAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
            async Task Check(int ore, int coal, bool allowed)
            {
                var fresh = MachineFamilyMainlineTests.Furnaces(ore, coal, loaded: true);
                app.Services.GetRequiredService<StateStore>().Snapshots[fresh.StateHash] = fresh;
                var unchanged = repo.Get(fresh);
                Assert.Equal(ledger.Revision, unchanged.Revision);
                var result = await (Task<JsonObject?>)method.Invoke(null,
                    [client, live, JsonSerializer.SerializeToNode(load), fresh.StateHash, queue.QueueId])!;
                Assert.Equal(allowed, result?["ready"]?.GetValue<bool>());
                var next = evaluator.Evaluate(fresh, ["farm.process_machines"], true, commitmentLedger: unchanged);
                Assert.Equal(allowed, next.Options[0].EventCandidates.Any(c => c.Available && c.Kind == "load_machine_input_tile"));
            }
            await Check(6, 2, true);
            await Check(slot == 0 ? 5 : 6, slot == 1 ? 1 : 2, false);
            var current = MachineFamilyMainlineTests.Furnaces(5, 1, loaded: true);
            var unavailable = evaluator.Evaluate(current, ["farm.process_machines"], true, commitmentLedger: repo.Get(current));
            Assert.DoesNotContain(unavailable.Options[0].EventCandidates, c => c.Available && c.Kind == "load_machine_input_tile");
            Assert.True(repo.CancelMaterial(current, "reserved", new()
            {
                StateHash = current.StateHash, ExpectedLedgerRevision = ledger.Revision, Reason = "released"
            }).Accepted);
            var released = repo.Get(current);
            Assert.False(new ActionQueueDispatchReadinessService().Evaluate(queue, load, released, current.StateHash, current).Ready);
            var restored = evaluator.Evaluate(current, ["farm.process_machines"], true, commitmentLedger: released);
            var replan = new DailyPlanCompiler().Compile(new EventCandidateRanker().Rank(new(), restored), current.StateHash);
            var rebuilt = new ActionQueueCompiler().Compile(replan, current, released);
            var terminal = Assert.Single(rebuilt.Items);
            Assert.Equal("executor.load_machine_input", terminal.OptionId);
            Assert.True(new ActionQueueDispatchReadinessService().Evaluate(rebuilt, terminal, released, current.StateHash, current).Ready);
            Assert.Equal(2, transport.Checks);
            Assert.Equal(0, transport.Executions);
        }
        finally
        {
            dir.Delete(true);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task MachineLoadDispatchLeavesUnboundLoadsAlone(string? id)
    {
        using var client = new HttpClient();
        var item = JsonSerializer.SerializeToNode(new
        {
            option_id = "executor.load_machine_input",
            normalized_command = new { parameters = new[] { new { name = "machine_support_intent_id", value = id } } }
        });
        var method = typeof(LiveTrainingOptions).Assembly.GetType("Program", true)!
            .GetMethod("ReadDispatchReadinessAsync", BindingFlags.Static | BindingFlags.NonPublic)!;
        Assert.Null(await (Task<JsonObject?>)method.Invoke(null, [client, new LiveTrainingOptions(), item, "state", "queue"])!);
    }

    [Theory, MemberData(nameof(MachineLoadCases))]
    public async Task MachineLoadDispatchRechecksBeforeNativeCall(string option, bool coffee, string change)
    {
        const string goal = "goal.economy.earn_money";
        var s = LoadSource(coffee);
        var dir = Directory.CreateTempSubdirectory("load-guard-");
        var repo = new FileStrategyCommitmentRepository(dir.FullName);
        var options = new LiveTrainingOptions
        {
            BackendUrl = "http://test", BridgeSnapshotUrl = "http://test/fixture/snapshot", ExecutorUrl = "http://test",
            RunId = "load", SaveIsolationPath = "isolated", UseDailyPlan = true, Goal = goal,
            ManifestPath = Path.Combine(dir.FullName, "manifest.json"),
            SnapshotArtifactMode = ContentAddressedJsonArtifactStore.PlainMode
        };
        void Bind(bool place)
        {
            var result = repo.UpsertMachineSupport(s, new()
            {
                StateHash = s.StateHash, ExpectedLedgerRevision = repo.Get(s).Revision,
                SourceDecisionId = "test", IntentId = "intent:keg", GoalId = goal,
                Stage = place ? MachineSupportIntentStages.PlacementBound : MachineSupportIntentStages.CraftSelected,
                QualifiedItemId = "(BC)12", ItemId = "12", DemandClass = "production_capacity_requirement",
                SupportKind = "machine_capacity_current_backlog", EvidenceStatus = "complete",
                GrossBenefit = 400, OpportunityCost = 60, NetBenefit = 340, SupportScore = 0.034,
                RequiredAdditionalMachineCount = 1, TargetLocationId = place ? "Farm" : "",
                TargetTileX = place ? 64 : null, TargetTileY = place ? 15 : null
            });
            Assert.True(result.Accepted, string.Join(",", result.Errors));
        }
        void Reserve(int quantity, bool stone = false)
        {
            var result = repo.UpsertMaterial(s, new()
            {
                StateHash = s.StateHash, ExpectedLedgerRevision = repo.Get(s).Revision,
                ReservationId = "reserve", SourceDecisionId = "elsewhere", GoalId = "goal.other",
                NodeId = "player:123", SlotIndex = stone ? 1 : 0, QualifiedItemId = stone ? "(O)390" : coffee ? "(O)433" : "(O)262",
                Quantity = quantity, Purpose = "other work"
            });
            Assert.True(result.Accepted, string.Join(",", result.Errors));
        }
        try
        {
            var ordinary = option == "farm.process_machines";
            if (!ordinary)
            {
                Bind(false);
                Bind(true);
            }
            var units = coffee ? 5 : 1;
            if (change == "stone") Reserve(1, true);
            if (change == "exact") Reserve(units);
            if (change == "short") Reserve(units + 1);
            if (change == "all") Reserve(units * 2);
            var ledger = change is "legacy" or "legacy-late" ? null : repo.Get(s);
            var available = new CandidateOptionAvailabilityEvaluator().Evaluate(s, [option], commitmentLedger: ledger);
            var ranked = new EventCandidateRanker().Rank(new(), available, goal);
            var plan = new DailyPlanCompiler().Compile(ranked, s.StateHash, goal);
            var queue = new ActionQueueCompiler().Compile(plan, s, ledger);
            if (change is "short" or "all")
            {
                Assert.DoesNotContain(queue.Items, i => i.OptionId == "executor.load_machine_input" && i.Status == "pending");
                return;
            }
            Assert.Equal("pending", queue.Status);
            var load = Assert.Single(queue.Items);
            Assert.Equal("executor.load_machine_input", load.OptionId);
            if (ordinary)
                Assert.DoesNotContain(load.NormalizedCommand.Parameters,
                    p => p.Name == "machine_support_intent_id" && !string.IsNullOrWhiteSpace(p.Value));
            else
                Assert.Contains(load.NormalizedCommand.Parameters, p => p.Name == "machine_support_intent_id" && p.Value == "intent:keg");
            if (change is "late" or "legacy-late") Reserve(units * 2);
            if (change == "drift") Bind(true);
            if (change == "completed") repo.Get(LoadSource(coffee, 30));
            var blocked = change is "late" or "legacy-late" or "drift" or "completed";
            var check = new ActionQueueDispatchReadinessService().Evaluate(queue, load, repo.Get(s), s.StateHash, s);
            Assert.Equal(!blocked, check.Ready);

            using var app = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            {
                services.RemoveAll<IStrategyCommitmentRepository>();
                services.AddSingleton<IStrategyCommitmentRepository>(repo);
            }));
            app.Services.GetRequiredService<StateStore>().Snapshots[s.StateHash] = s;
            using var transport = new LoadTransport(app.Server.CreateHandler(), options, s);
            using var client = new HttpClient(transport);
            var program = typeof(LiveTrainingOptions).Assembly.GetType("Program", true)!;
            MethodInfo Method(string name) => program.GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static)!;
            if (!blocked)
            {
                var item = JsonSerializer.SerializeToNode(load)!;
                var reply = await (Task<JsonObject?>)Method("ReadDispatchReadinessAsync").Invoke(null,
                    [client, options, item, s.StateHash, queue.QueueId])!;
                Assert.True(reply?["ready"]?.GetValue<bool>());
            }
            else
            {
                Directory.CreateDirectory(options.SnapshotDir);
                string Write(string name, object value)
                {
                    var path = Path.Combine(dir.FullName, name + ".json");
                    File.WriteAllText(path, JsonSerializer.Serialize(value));
                    return path;
                }
                var before = Write("before", s);
                var compiled = Write("queue", queue);
                var result = await (Task<JsonObject>)Method("ExecuteRuntimeTestHarnessAsync").Invoke(null,
                    [client, client, options, 1, before, JsonSerializer.SerializeToNode(s), JsonSerializer.SerializeToNode(queue),
                     s.StateHash, queue.QueueId, Write("plan", plan), Write("ranking", new { ranked_event_candidates = ranked }),
                     compiled, before, s.StateHash, "", -1, compiled, null, new List<JsonObject>(), true, null, null])!;
                Assert.True(result["selected_queue_redecision_required"]!.GetValue<bool>());
                Assert.Equal(1, result["dispatch_gate_replan_count"]!.GetValue<int>());
            }
            Assert.Equal(1, transport.Checks);
            Assert.Equal(0, transport.Executions);
        }
        finally
        {
            var snapshots = new DirectoryInfo(options.SnapshotDir);
            if (snapshots.Exists)
            {
                foreach (var file in snapshots.GetFiles()) file.Delete();
                snapshots.Delete();
            }
            foreach (var file in dir.GetFiles()) file.Delete();
            dir.Delete();
        }
    }

    private sealed class LoadTransport(HttpMessageHandler backend, LiveTrainingOptions options, SnapshotEnvelope s)
        : DelegatingHandler(backend)
    {
        public int Checks { get; private set; }
        public int Executions { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/fixture/snapshot")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(s) });
            if (path == options.ExecutorEndpointPath)
            {
                Executions++;
                throw new InvalidOperationException("Unexpected native load request");
            }
            if (path.EndsWith("/dispatch-readiness", StringComparison.Ordinal)) Checks++;
            return base.SendAsync(request, token);
        }
    }
}
