using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Core.Execution;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Strategy;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed partial class ActionQueueCompilerTests
{
    private static StrategyCommitmentLedger HoldCash(SnapshotEnvelope snapshot, int amount,
        int currency = 0, StrategyCommitmentLedger? prior = null, bool cancel = false)
    {
        const string now = "2026-12-25T09:00:00Z";
        var id = "payment:" + (prior?.Revision ?? 0);
        var service = new CurrencyReservationLedgerService();
        var result = service.Upsert(prior, snapshot, new CurrencyReservationUpsertRequest
        {
            StateHash = snapshot.StateHash, ExpectedLedgerRevision = prior?.Revision ?? 0,
            ReservationId = id, SourceDecisionId = "other:" + id, GoalId = "earn_money",
            CurrencyId = currency, Amount = amount, Purpose = "purchase"
        }, now);
        Assert.True(result.Accepted, string.Join(",", result.Errors));
        if (!cancel) return result.Ledger!;
        var release = service.Cancel(result.Ledger, snapshot, id, new StrategyCommitmentCancelRequest
        {
            StateHash = snapshot.StateHash, ExpectedLedgerRevision = result.Ledger!.Revision, Reason = "replanned"
        }, now);
        Assert.True(release.Accepted, string.Join(",", release.Errors));
        return release.Ledger!;
    }

    private static SnapshotEnvelope SpendingSnapshot(SnapshotEnvelope s, int money, Action<JsonNode>? edit = null)
    {
        var state = JsonSerializer.SerializeToNode(s.State)!;
        var player = state["player"]!;
        player["inventory"] ??= JsonSerializer.SerializeToNode(new { status = "available", value = Array.Empty<int>() });
        player["money"] = JsonSerializer.SerializeToNode(new { status = "available", value = money });
        player["shop_currency_balances"] = JsonSerializer.SerializeToNode(new { status = "available", value = new
        {
            schema_version = "shop_currency_balances.v1",
            projection_status = "complete_locked_base_1.6.15_shop_menu_currency_domain",
            supported_currency_ids = NativeShopCurrencies.All.Select(c => c.Id),
            rows = NativeShopCurrencies.All.Select(c => new
                { currency_id = c.Id, currency_key = c.Key, balance = c.Id == 0 ? money : 500 })
        } });
        edit?.Invoke(state);
        s.SaveId = new() { Value = "TestFarm", Status = FieldStatus.Available };
        s.PlayerId = new() { Value = "123", Status = FieldStatus.Available };
        s.State = state.Deserialize<Dictionary<string, JsonElement>>()!;
        s.StateHash = SnapshotHash.ComputeStateHash(s.State);
        return s;
    }

    private const string CopperQuote = """
        {"item_id":"378","qualified_item_id":"(O)378","synced_key":"ore","stack":1,"quality":0,
         "price":75,"stock":100,"currency_balance":500,"can_buy_item":true,
         "can_afford_one_with_currency":true,"can_afford_one_with_trade_item":true,
         "could_inventory_accept":true,"executor_purchase_enabled":true,"executor_purchase_preview_enabled":true}
        """;

    private const string SeedQuote = """
        {"item_id":"472","qualified_item_id":"(O)472","synced_key":"seed","stack":1,"quality":0,
         "price":20,"stock":100,"currency_balance":500,"can_buy_item":true,
         "can_afford_one_with_currency":true,"can_afford_one_with_trade_item":true,
         "could_inventory_accept":true,"executor_purchase_enabled":true,"executor_purchase_preview_enabled":true}
        """;

    private static SnapshotEnvelope ShopPayment(bool preview = false, int currency = 0, bool seed = false) =>
        SpendingSnapshot(preview ? CandidateOptionAvailabilityEvaluatorTests.BuyPreviewSnapshot(seed ? SeedQuote : CopperQuote,
                shopId: seed ? "SeedShop" : "Blacksmith")
            : CandidateOptionAvailabilityEvaluatorTests.BuySnapshot(seed ? SeedQuote : CopperQuote), 500, state =>
        {
            var menu = state["menus"]!;
            menu["sleep_prompt_context"] = JsonSerializer.SerializeToNode(new { status = "available", value = new { } });
            var stock = preview ? state["locations"]!["shops"]!["value"]!["shops"]![0]!["stock_preview"]!
                : menu["shop_stock"]!["value"]!;
            stock["currency"] = currency;
        });

    [Theory]
    [InlineData(425, 1, 0, 0, false, true)]
    [InlineData(426, 1, 0, 0, false, false)]
    [InlineData(426, 1, 0, 0, true, true)]
    [InlineData(350, 2, 0, 0, false, true)]
    [InlineData(351, 2, 0, 0, false, false)]
    [InlineData(500, 1, 1, 0, false, true)]
    [InlineData(500, 1, 0, 1, false, true)]
    [InlineData(426, 1, 1, 1, false, false)]
    public void SpendingDirectShop(int held, int count, int reservedCurrency, int shopCurrency, bool cancel, bool allowed)
    {
        var s = ShopPayment(currency: shopCurrency);
        var ledger = HoldCash(s, held, reservedCurrency, cancel: cancel);
        var request = CopperOrders(s, count);
        var compiler = new ActionQueueCompiler();
        var original = compiler.Compile(request, s);
        Assert.Equal("pending", original.Status);
        if (count == 1)
        {
            var purchase = Assert.Single(original.Items);
            Assert.Equal(allowed, new ActionQueueDispatchReadinessService()
                .Evaluate(original, purchase, ledger, s.StateHash, s).Ready);
        }
        var result = compiler.Compile(request, s, ledger);
        Assert.Equal(allowed ? "pending" : "blocked", result.Status);
        if (!allowed) Assert.Contains("payment_currency_reserved", result.Items.Last().BlockingReasons);
        Assert.Equal("pending", compiler.Compile(request, s, HoldCash(s, 1)).Status);
    }

    private static SmallModelActionEnvelope CopperOrders(SnapshotEnvelope s, int count)
    {
        var request = Request(s.StateHash, "executor.buy_shop_item");
        request.Actions = Enumerable.Range(0, count).Select(i => new SmallModelAction
        {
            ActionId = "order:" + i, OptionId = "executor.buy_shop_item",
            Parameters = [new() { Name = "qualified_item_id", Value = "(O)378" }, new() { Name = "quantity", Value = "1" }]
        }).ToArray();
        return request;
    }

    [Theory]
    [InlineData(149, "blocked")]
    [InlineData(150, "pending")]
    public void SpendingDirectOrdersStillCheckUnreservedWallet(int balance, string expected)
    {
        var s = SpendingSnapshot(ShopPayment(), balance, state =>
            state["menus"]!["shop_stock"]!["value"]!["entries"]![0]!["currency_balance"] = balance);
        var queue = new ActionQueueCompiler().Compile(CopperOrders(s, 2), s);
        Assert.Equal(expected, queue.Status);
        if (expected == "blocked") Assert.Contains("payment_queue_balance_exceeded", queue.Items.Last().BlockingReasons);
    }

    [Theory]
    [InlineData(99, "none", 1)]
    [InlineData(99, "empty", 1)]
    [InlineData(99, "cancelled", 1)]
    [InlineData(99, "different_currency", 1)]
    [InlineData(99, "menu_only", 1)]
    [InlineData(99, "other_wallet", 2)]
    [InlineData(500, "reserved", 1)]
    [InlineData(100, "none", 2)]
    [InlineData(100, "cancelled", 2)]
    public void SpendingJointShoppingKeepsAffordablePrimary(int balance, string mode, int expected)
    {
        var s = SpendingSnapshot(ShopPayment(seed: true), balance, state =>
        {
            var stock = state["menus"]!["shop_stock"]!["value"]!;
            if (mode == "menu_only")
            {
                state["player"]!.AsObject().Remove("shop_currency_balances");
                state["player"]!.AsObject().Remove("money");
            }
            if (mode == "other_wallet") stock["currency"] = 1;
            var entries = stock["entries"]!.AsArray();
            entries[0]!["currency_balance"] = mode == "other_wallet" ? 500 : balance;
            var second = entries[0]!.DeepClone();
            second["item_id"] = "474";
            second["qualified_item_id"] = "(O)474";
            second["synced_key"] = "second";
            second["price"] = 80;
            entries.Add(second);
            stock["entry_count"] = entries.Count;
        });
        var ledger = mode switch
        {
            "empty" => new StrategyCommitmentLedger { SaveId = s.SaveId.Value!, PlayerId = s.PlayerId.Value! },
            "cancelled" => HoldCash(s, 1, cancel: true),
            "different_currency" => HoldCash(s, 1, currency: 1),
            "reserved" => HoldCash(s, 401),
            _ => null
        };
        var available = new CandidateOptionAvailabilityEvaluator().Evaluate(s, ["economy.buy_supplies"], commitmentLedger: ledger);
        var ranked = new EventCandidateRanker().Rank(new(), available);
        Assert.Equal(2, ranked.Length);
        var primary = ranked.Single(row => row.UnitPrice == 20);
        var plan = new DailyPlanCompiler().CompileJointRequest(new()
        {
            UseJointCalendar = true, StateHash = s.StateHash, RankedEventCandidates = ranked,
            PrimaryCandidateIds = [primary.CandidateId]
        }, s, 900, 60, 270, ledger);
        var orders = plan.Steps.Where(step => step.Kind == "buy_shop_item").ToArray();
        Assert.Equal(expected, orders.Length);
        Assert.Equal("(O)472", SnapshotValueReader.ReadParameter(orders[0].Parameters, "qualified_item_id"));
        var queue = new ActionQueueCompiler().Compile(plan, s, ledger);
        if (mode == "menu_only")
        {
            Assert.Equal("blocked", queue.Status);
            Assert.Contains("player.money", queue.Items.SelectMany(item => item.MissingStateFactors));
        }
        else Assert.Equal("pending", queue.Status);
    }

    [Theory]
    [InlineData("fishing.collect_crab_pots")]
    [InlineData("economy.buy_supplies")]
    public void SpendingDoesNotSacrificeFundedOrderForUnfundedSecondOrder(string option)
    {
        var s = SpendingSnapshot(CrabPotSupplyMainlineTests.VisitSnapshot("ready"), 1505);
        var held = HoldCash(s, 1);
        var evaluator = new CandidateOptionAvailabilityEvaluator();
        var compiler = new ActionQueueCompiler();
        SmallModelPlanEnvelope SelectOrders(StrategyCommitmentLedger? ledger)
        {
            var available = evaluator.Evaluate(s, [option], commitmentLedger: ledger);
            var ranked = new EventCandidateRanker().Rank(new(), available, "goal.fishing.complete_master_angler")
                .OrderByDescending(row => row.UnitPrice).ToArray();
            for (int i = 0; i < ranked.Length; i++) ranked[i].Rank = i + 1;
            return new DailyPlanCompiler().CompileWithPrimaryGoal(ranked, s.StateHash, 1000,
                ranked.Length == 2 ? [ranked[0].CandidateId] : [], [ranked.Last().CandidateId], availableMinutes: 20);
        }
        var original = SelectOrders(null);
        Assert.Equal(2, original.Steps.Count(step => step.Kind == "buy_shop_item"));
        Assert.Equal("blocked", compiler.Compile(original, s, held).Status);
        var plan = SelectOrders(held);
        Assert.Single(plan.Steps.Where(step => step.Kind == "buy_shop_item"));
        Assert.Equal("pending", compiler.Compile(plan, s, held).Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SpendingOnlyUsesThePreparedCropPaymentOnce(bool route)
    {
        var s = ShopPayment(route, seed: true);
        const string shop = "SeedShop";
        var ledger = HoldCash(s, 480);
        ledger.CropPlantingCommitments = [new() { CommitmentId = "plant", SourceDecisionId = "grow",
            SeedQualifiedItemId = "(O)472", TileCount = 1 }];
        var cash = new CurrencyReservationLedgerService().Upsert(ledger, s, new CurrencyReservationUpsertRequest
        {
            StateHash = s.StateHash, ExpectedLedgerRevision = ledger.Revision,
            ReservationId = "plant:seed-purchase:money", SourceDecisionId = "grow", GoalId = "earn_money",
            Purpose = "crop_seed_purchase:plant", Amount = 20
        }, "now");
        Assert.True(cash.Accepted);
        var marker = new ReservationPortfolioCommitRequest
        {
            PortfolioId = "seed.step", SourceDecisionId = "seed.step", GoalId = "earn_money",
            StateHash = s.StateHash, ExpectedLedgerRevision = cash.Ledger!.Revision,
            SeedPurchase = new("plant", "(O)472", shop, 20)
        };
        var service = new ReservationPortfolioLedgerService();
        var reply = service.Commit(cash.Ledger, s, marker, "now");
        Assert.True(reply.Accepted, string.Join(",", reply.Errors));
        var prepared = reply.Ledger!;
        var evaluator = new CandidateOptionAvailabilityEvaluator();
        var intent = new OptionAvailabilityCandidate
        {
            OptionId = "economy.buy_supplies",
            Parameters = [new() { Name = "continuation.seed_purchase_marker", Value = marker.PortfolioId },
                new() { Name = "continuation.option_id", Value = "economy.buy_supplies" },
                new() { Name = "continuation.qualified_item_id", Value = "(O)472" },
                new() { Name = "continuation.shop_id", Value = shop },
                new() { Name = "continuation.max_unit_price", Value = "20" }]
        };
        var options = evaluator.Evaluate(s, [intent], true, prepared);
        var plan = new DailyPlanCompiler().Compile(new EventCandidateRanker().Rank(new(), options), s.StateHash);
        Assert.True(plan.Steps.Length > 0, string.Join(",", options.Options.Single().BlockingReasons));
        var compiler = new ActionQueueCompiler();
        var good = compiler.Compile(plan, s, prepared);
        Assert.True(good.Status == "pending", string.Join(",", good.Items.SelectMany(i => i.BlockingReasons)));
        Assert.Equal("blocked", compiler.Compile(plan, s, cash.Ledger).Status);
        Assert.Equal("blocked", compiler.Compile(plan, s).Status);
        marker.SeedPurchase = marker.SeedPurchase with { ShopId = "Other" };
        var wrong = service.Commit(cash.Ledger, s, marker, "now").Ledger!;
        Assert.Equal("blocked", compiler.Compile(plan, s, wrong).Status);
        var order = Assert.Single(good.Items, i => i.OptionId is "executor.buy_shop_item" or
            "executor.traverse_connector" or "executor.interact");
        var dispatch = new ActionQueueDispatchReadinessService();
        Assert.True(dispatch.Evaluate(good, order, prepared, s.StateHash, s).Ready);
        Assert.False(dispatch.Evaluate(good, order, wrong, s.StateHash, s).Ready);
        Assert.False(dispatch.Evaluate(good, order, cash.Ledger!, s.StateHash, s).Ready);
        var ordinary = evaluator.Evaluate(s, new[] { "economy.buy_supplies" }, true, prepared);
        Assert.Empty(new EventCandidateRanker().Rank(new(), ordinary));
        if (!route)
        {
            plan.Steps = [plan.Steps[0], plan.Steps[0]];
            Assert.Contains("seed_purchase_marker_invalid", compiler.Compile(plan, s, prepared).Items.Last().BlockingReasons);
        }
    }

    [Theory]
    [InlineData("shop", 75, 500)]
    [InlineData("seed", 20, 500)]
    [InlineData("house", 10000, 20000)]
    [InlineData("route", 75, 500)]
    [InlineData("animal", 800, 5000)]
    [InlineData("building", 4000, 9000)]
    [InlineData("upgrade", 12000, 17000)]
    public void SpendingRechecksCurrentAndPriorPlans(string kind, int cost, int money)
    {
        var upgrade = kind == "upgrade";
        var s = kind switch
        {
            "shop" or "route" => ShopPayment(kind == "route"),
            "seed" => ShopPayment(seed: true),
            "house" => SpendingSnapshot(MarriageHouseMainlineTests.Snapshot(0, 1, cost, "(O)388", 450, money, 500, "ready", -1), money),
            "animal" => SpendingSnapshot(AnimalPurchaseMainlineTests.Snapshot(1, 4), money),
            _ => SpendingSnapshot(upgrade ? BuildingConstructionMainlineTests.UpgradeSnapshot()
                : BuildingConstructionMainlineTests.Snapshot(), money, state =>
            {
                var player = state["player"]!;
                var row = player["building_construction_catalog"]!["value"]!["rows"]![0]!;
                var slots = state["farm"]!["material_inventory_graph"]!["value"]!["inventory_nodes"]![0]!["slots"]!;
                if (upgrade)
                {
                    row["build_cost"] = cost;
                    row["expected_money_before"] = money;
                    foreach (var (index, amount) in new[] { (0, 450), (1, 200) })
                    {
                        slots[index]!["stack"] = amount;
                        row["build_materials"]![index]!["required_count"] = amount;
                        row["build_materials"]![index]!["available_count"] = amount;
                    }
                }
                player["inventory"]!["value"] = slots.DeepClone();
            })
        };
        var intent = new OptionAvailabilityCandidate
        {
            ActorIsHost = true, OptionId = kind switch
            {
                "animal" => "animals.purchase", "shop" or "route" or "seed" => "economy.buy_supplies",
                "house" => "housing.advance_farmhouse", _ => "buildings.construct"
            }
        };
        if (intent.OptionId == "buildings.construct")
            intent.Parameters = [new() { Name = "building_type", Value = upgrade ? "Big Barn" : "Coop" },
                new() { Name = "placement_location_id", Value = "Farm" }, new() { Name = "construction_reason", Value = "animal_capacity" }];
        var compiler = new ActionQueueCompiler();
        var evaluator = new CandidateOptionAvailabilityEvaluator();
        var exact = HoldCash(s, money - cost);
        var shortByOne = HoldCash(s, 1, prior: exact);
        var options = evaluator.Evaluate(s, [intent], true, exact);
        var plan = new DailyPlanCompiler().Compile(new EventCandidateRanker().Rank(new(), options), s.StateHash);
        Assert.True(plan.Steps.Length > 0, string.Join(",", options.Options.Single().BlockingReasons));
        var good = compiler.Compile(plan, s, exact);
        Assert.True(good.Status == "pending", string.Join(",", good.Items.SelectMany(i => i.BlockingReasons)));
        var stale = compiler.Compile(plan, s, shortByOne);
        Assert.Contains("payment_currency_reserved", stale.Items.SelectMany(i => i.BlockingReasons));
        var blocked = evaluator.Evaluate(s, [intent], true, shortByOne);
        Assert.DoesNotContain(blocked.Options.Single().EventCandidates, c => c.Available);
        Assert.DoesNotContain(blocked.Options.Single().EconomicCandidates, c => c.Available);
        var retry = new DailyPlanCompiler().Compile(new EventCandidateRanker().Rank(new(), blocked), s.StateHash);
        Assert.NotEqual("pending", compiler.Compile(retry, s, shortByOne).Status);

        var order = Assert.Single(good.Items, i => i.OptionId is "executor.buy_shop_item" or
            "executor.purchase_farmhouse_upgrade" or "executor.purchase_animal" or "executor.construct_building" or
            "executor.traverse_connector" or "executor.interact");
        var service = new ActionQueueDispatchReadinessService();
        var funded = service.Evaluate(good, order, exact, s.StateHash, s);
        Assert.True(funded.Ready, string.Join(",", funded.BlockingReasons));
        var released = HoldCash(s, 1, prior: exact, cancel: true);
        var restored = service.Evaluate(good, order, released, s.StateHash, s);
        Assert.True(restored.Ready, string.Join(",", restored.BlockingReasons));
        var denied = service.Evaluate(good, order, shortByOne, s.StateHash, s);
        Assert.False(denied.Ready, order.OptionId + ":" + denied.Status);
        Assert.Contains("payment_currency_reserved", denied.BlockingReasons);

        if (kind == "route")
        {
            var parameters = order.NormalizedCommand.Parameters;
            Assert.Single(parameters, p => p.Name == "continuation.max_unit_price").Value = "1";
            Assert.Contains("payment_currency_reserved",
                service.Evaluate(good, order, shortByOne, s.StateHash, s).BlockingReasons);
            Assert.Single(parameters, p => p.Name == "continuation.quantity").Value = "0";
            Assert.False(service.Evaluate(good, order, shortByOne, s.StateHash, s).Ready);
        }
    }
}
