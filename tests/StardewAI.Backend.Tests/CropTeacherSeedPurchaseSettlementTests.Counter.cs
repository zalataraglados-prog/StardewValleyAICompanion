using System.Text.Json;
using System.Text.Json.Nodes;
using System.Net;
using System.Net.Http.Json;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.LiveTrainingLoop;
using StardewAI.RuntimeTestHarness;
using StardewAI.Testing;

namespace StardewAI.Backend.Tests;

public sealed partial class CropTeacherSeedPurchaseSettlementTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(6)]
    [InlineData(3, "restore")]
    [InlineData(3, "discount")]
    [InlineData(3, "lost")]
    [InlineData(3, "cheaper")]
    [InlineData(3, "replaced-stock")]
    [InlineData(3, "shop")]
    [InlineData(3, "full")]
    [InlineData(3, "disabled")]
    [InlineData(3, "depleted")]
    [InlineData(3, "menu")]
    [InlineData(3, "quality")]
    [InlineData(3, "alternative")]
    [InlineData(3, "other-commitment")]
    [InlineData(3, "remaining")]
    public async Task OwnedCounterPreparesOnlyOneAuthorizedUnitAndClosesOnLast(int missing, string mode = "")
    {
        using var f = new Fixture(tiles: missing + 1, budget: missing * 80, otherSeeds: 39);
        var price = mode == "discount" ? 75 : 80;
        SetInitialRouteSource(f, false, "warp", source => CounterMenu(source.Before, price));
        using var runtime = new RuntimeFixture(f);
        using var inputs = new OwnerInputs(f);
        using var files = new OwnerFiles(f, runtime, inputs);
        await using var first = mode == "restore" ? null : await files.Open();
        var options = runtime.LiveOptions;
        options.RunId = files.Options.RunId;
        options.BridgeSnapshotUrl = "http://test/fixture/snapshot";
        options.ExecutorUrl = "http://test";
        options.UseRuntimeTestHarnessExecutor = true;
        options.EmitQueueExecutionReceipt = true;
        options.SnapshotArtifactMode = "plain";
        Directory.CreateDirectory(options.SnapshotDir);
        options.UseDailyPlan = options.UseJointDailyCalendar = options.RequireExecutorFeedback = true;
        options.MaxQueueItemAttempts = 12;
        using var game = new CounterGame(f.Before, runtime, mode, price);
        using var http = new HttpClient(game);
        var suppressed = new List<JsonObject>();
        for (var iteration = 1; iteration <= missing; iteration++)
        {
            await using var resumed = first is null ? await files.Open() : null;
            var owner = first ?? resumed!;
            if (owner.HeadRecoveryRequired)
                await owner.RestoreHeadAsync(runtime.Client, files.Recovery + "-" + iteration, files.Post);
            var snapshot = game.Current;
            var step = CropTeacherRunPlanner.Evaluate(inputs.Plan, inputs.Request, snapshot,
                resourceLedger: runtime.Repository.Get(snapshot));
            Assert.Equal(missing - iteration + 1, step.RemainingQuantity);
            if (iteration == 2 && mode is not ("" or "restore" or "lost" or "discount"))
            {
                if (mode == "other-commitment") step = step with { CommitmentId = "another" };
                if (mode == "remaining") step = step with { RemainingQuantity = missing };
                var ex = await Assert.ThrowsAsync<InvalidDataException>(() => BuildManagedOperation(runtime, inputs, owner, step, iteration));
                Assert.Contains("Retained seed counter", ex.Message);
                Assert.Null(owner.Pending);
                Assert.Equal(1, game.Payments);
                Assert.Equal(1, runtime.Handler.Settlements);
                Assert.Equal(0, game.Closes);
                return;
            }
            object? build = null;
            var op = (await BuildManagedOperation(runtime, inputs, owner, step, iteration, b => build = b))!;
            T Get<T>(string name) => (T)build!.GetType().GetProperty(name)!.GetValue(build)!;
            var queue = Get<JsonObject>("Queue");
            var envelope = queue.Deserialize<ActionQueueEnvelope>(JsonOptions)!;
            Assert.Equal("pending", envelope.Status);
            var buy = Assert.Single(envelope.Items, item => item.OptionId == "executor.buy_shop_item");
            Assert.Contains(buy.NormalizedCommand.Parameters, p => p.Name == "quantity" && p.Value == "1");
            Assert.Equal(iteration == missing ? 1 : 0, envelope.Items.Count(item => item.OptionId == "executor.close_menu"));
            var path = Path.Combine(options.SnapshotDir, $"compiled-queue-{iteration:D4}.json");
            await File.WriteAllTextAsync(path, queue.ToJsonString(new(JsonOptions) { WriteIndented = true }), System.Text.Encoding.UTF8);
            var selected = InvokeLive<string>("ValidateCropTeacherSeedQueueBeforeDispatch",
                Get<CropTeacherSeedPurchaseRuntime>("SeedPurchaseSupport"), owner, op, queue, path);
            var source = owner.CurrentSnapshotPath;
            Task<JsonObject> Execute() => InvokeLive<Task<JsonObject>>("ExecuteRuntimeTestHarnessCoreAsync",
                http, http, options, iteration, source, Get<JsonObject>("BeforeSnapshot"), queue, snapshot.StateHash,
                envelope.QueueId, Get<string>("ModelPlanPath"), Get<string>("RankingPath"), path, source, snapshot.StateHash,
                selected, -1, path, null!, suppressed, true, Get<string>("SnapshotUrl"), "full", null!);
            Task<JsonObject> Dispatch() => InvokeLive<Task<JsonObject>>("ExecuteCropTeacherManagedOperationAsync", http, http, options,
                iteration, owner, op, path, (Func<Task<JsonObject>>)Execute);
            if (mode == "lost" && iteration == 2)
            {
                await Assert.ThrowsAsync<IOException>(Dispatch);
                Assert.Same(op, owner.Pending);
                await Assert.ThrowsAsync<InvalidOperationException>(Dispatch);
                await Assert.ThrowsAsync<InvalidOperationException>(() => BuildManagedOperation(runtime, inputs, owner, step, iteration + 1));
                Assert.Equal(1, runtime.Handler.Settlements);
                Assert.Equal(2, game.Payments);
                Assert.Equal(0, game.Closes);
                return;
            }
            await Dispatch();
            Assert.Equal(iteration, game.Payments);
            Assert.Equal(iteration, runtime.Handler.Settlements);
            Assert.Null(owner.Pending);
        }
        Assert.Equal(1, game.Closes);
        Assert.Equal(350 + (80 - price) * missing, game.Current.State["player"].GetProperty("money").GetProperty("value").GetInt32());
    }

    private sealed class CounterGame(SnapshotEnvelope start, RuntimeFixture runtime, string mode, int price) : HttpMessageHandler
    {
        private readonly HttpMessageInvoker backend = new(runtime.Handler, disposeHandler: false);
        private readonly SeedCounterSession visit = new();
        private readonly object menu = new(), row = new();
        internal SnapshotEnvelope Current { get; private set; } = start;
        internal int Payments { get; private set; }
        internal int Closes { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.RequestUri!.AbsolutePath == "/fixture/snapshot")
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(Current, options: JsonOptions) };
            if (request.RequestUri.AbsolutePath != runtime.LiveOptions.ExecutorEndpointPath)
                return await backend.SendAsync(request, token);
            var bound = (await request.Content!.ReadFromJsonAsync<TrainingExecutionRequest>(JsonOptions, token))!;
            Assert.Equal(Current.StateHash, bound.BeforeStateHash);
            var order = Assert.IsType<OwnedSeedCounterBinding>(bound.OwnedSeedCounter);
            var balance = Current.State["player"].GetProperty("money").GetProperty("value").GetInt32();
            var purchase = bound.OptionId == "executor.buy_shop_item";
            if (purchase)
            {
                Assert.Equal(0, Closes);
                Assert.Equal(1, bound.Quantity);
                Assert.Equal(price, bound.ExpectedUnitPrice);
                Assert.Equal(balance, order.MoneyBefore);
                Assert.False(visit.AllowsPayment(bound, menu, row, "OtherShop", balance));
                Assert.False(visit.AllowsPayment(bound, menu, row, "SeedShop", balance - 1));
                if (Payments > 0)
                {
                    Assert.False(visit.AllowsPayment(bound, new object(), row, "SeedShop", balance));
                    Assert.False(visit.AllowsPayment(bound, menu, new object(), "SeedShop", balance));
                }
                Assert.True(visit.AllowsPayment(bound, menu, row, "SeedShop", balance));
                Current = MoneyCropTeacherFixture.CreateSnapshot("SeedAcquisitionPurchase", Current, 1, price);
                ChangeState(Current, "menus", m =>
                {
                    var shop = m["shop_stock"]!["value"]!;
                    var line = shop["entries"]![0]!;
                    line["currency_balance"] = balance - price;
                    switch (mode)
                    {
                        case "cheaper": line["price"] = 79; line["total_price_for_one_purchase"] = 79; break;
                        case "replaced-stock": line["synced_key"] = "other-stock"; break;
                        case "shop": shop["shop_id"] = "OtherShop"; break;
                        case "full": line["could_inventory_accept"] = false; break;
                        case "disabled": shop["executor_purchase_enabled"] = false; break;
                        case "depleted": line["infinite_stock"] = false; line["stock"] = 0; break;
                        case "menu": m["active_menu"]!["value"]!["type"] = "DialogueBox"; break;
                        case "quality": line["quality"] = 2; break;
                        case "alternative": shop["entries"]!.AsArray().Add(line.DeepClone()); break;
                    }
                });
                Payments++;
                visit.RecordPayment(bound, menu, row);
                Assert.False(visit.AllowsPayment(bound, menu, row, "SeedShop", balance));
                if (mode == "lost" && Payments == 2) throw new IOException("Native result lost after payment.");
            }
            else
            {
                Assert.Equal("executor.close_menu", bound.OptionId);
                Assert.False(visit.AllowsClose(bound, new object(), "SeedShop"));
                Assert.True(visit.AllowsClose(bound, menu, "SeedShop"));
                Closes++;
                Current = MoneyCropTeacherFixture.CreateSnapshot("SeedAcquisitionWait", Current);
                ChangeState(Current, "menus", m =>
                {
                    m["active_menu"]!["value"] = new JsonObject { ["is_open"] = false };
                    m["shop_stock"]!["status"] = "unavailable";
                    m["shop_stock"]!["reason"] = "shop_menu_not_open";
                    m["shop_stock"]!["value"] = null;
                });
            }
            Current.StateHash = SnapshotHash.ComputeStateHash(Current.State);
            runtime.Store.Snapshots[Current.StateHash] = Current;
            var result = new TrainingExecutionResult
            {
                RunId = bound.RunId, QueueId = bound.QueueId, QueueItemId = bound.QueueItemId,
                OptionId = bound.OptionId, BeforeStateHash = bound.BeforeStateHash, Status = "applied", FeedbackAvailable = true,
                PrimitiveKind = bound.OptionId["executor.".Length..], PrimitiveVerificationStatus = "verified",
                RequestedEffect = "purchase", ObservedEffect = "verified",
                PrimitiveVerificationReasons = purchase ? ["money_decreased_by_price", "inventory_count_increased_by_exact_output_stack"] : ["menu_closed"],
                ChangedFacts = purchase ? [
                    new() { Path = "player.money", Before = balance.ToString(), After = (balance - price).ToString() },
                    new() { Path = "player.inventory.(O)745.count", Before = (39 + Payments).ToString(), After = (40 + Payments).ToString() }
                ] : [new() { Path = "menus.active_menu.is_open", Before = "true", After = "false" }]
            };
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(result, options: JsonOptions) };
        }
        protected override void Dispose(bool disposing) { if (disposing) backend.Dispose(); base.Dispose(disposing); }
    }

    private static void CounterMenu(SnapshotEnvelope snapshot, int price)
    {
        var balance = snapshot.State["player"].GetProperty("money").GetProperty("value").GetInt32();
        ChangeState(snapshot, "player", node => node["energy"] = JsonSerializer.SerializeToNode(new { status = "available", value = 270 }));
        ChangeState(snapshot, "time", node => node["time"] = JsonSerializer.SerializeToNode(new { status = "available", value = 900 }));
        snapshot.State["menus"] = JsonSerializer.SerializeToElement(new
        {
            active_menu = new { status = "available", value = new { is_open = true, type = "ShopMenu" } },
            sleep_prompt_context = new { status = "available", value = new { prompt_open = false } },
            shop_stock = new { status = "available", value = new
            {
                shop_id = "SeedShop", currency = 0, read_only = false, safety_timer = -6, held_item_present = false,
                shop_on_purchase_present = false, executor_purchase_enabled = true, entries = new[] { new
                {
                    item_id = "745", qualified_item_id = "(O)745", synced_key = "(O)745", stack = 1, quality = 0, price,
                    executor_purchase_enabled = true, executor_block_reasons = Array.Empty<string>(), can_buy_item = true,
                    infinite_stock = true, stock = int.MaxValue, can_afford_one_with_currency = true, currency_balance = balance,
                    can_afford_one_with_trade_item = true, could_inventory_accept = true, total_price_for_one_purchase = price,
                    action_when_purchased_may_discard_or_mutate = false, is_recipe = false, trade_item = (string?)null
                } }
            } }
        });
    }
}
