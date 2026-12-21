using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Contracts.Training;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed partial class TeacherProductionTradeTests
{
    private const string Wood = "(O)388";
    private const string Ship = "economy.ship_items";

    [Theory]
    [InlineData(444, false, 0, true)]
    [InlineData(445, false, 0, false)]
    [InlineData(445, false, 1, true)]
    [InlineData(445, true, 0, true)]
    public void OptionalDetourUsesTheSameSpendableStockAsSales(int held, bool locked, int reserved, bool needed)
    {
        var (snapshot, ledger) = Stock(held, locked, reserved: reserved, development: true);
        static object Field(object value) => new { status = "available", value };
        var player = JsonSerializer.SerializeToNode(snapshot.State["player"])!;
        player["location_id"] = JsonSerializer.SerializeToNode(Field("FarmHouse"));
        player["tile_x"] = JsonSerializer.SerializeToNode(Field(2));
        player["tile_y"] = JsonSerializer.SerializeToNode(Field(2));
        snapshot.State["player"] = JsonSerializer.SerializeToElement(player);
        snapshot.State["locations"] = JsonSerializer.SerializeToElement(new
        {
            collision_grid = Field(new { location_id = "FarmHouse", width = 40, height = 10, notable_tiles = Array.Empty<object>() })
        });
        snapshot.State["current_location"] = JsonSerializer.SerializeToElement(new
        {
            home_context = Field(new { home_available = true, home_location_id = "FarmHouse",
                bed_tile_has_bed = true, bed_tile_x = 2, bed_tile_y = 1 })
        });
        snapshot.StateHash = SnapshotHash.ComputeStateHash(snapshot.State);
        var read = new StardewAI.Core.Strategy.StrategyCommitmentRead(snapshot, _ => ledger);
        var pickup = new PolicyEventCandidatePrediction
        {
            CandidateId = "stock", Kind = "collect_spawned_object", OptionId = "foraging.collect_spawned_objects",
            LocationId = "FarmHouse", TileX = 22, TileY = 2, Available = true, TimelineStatus = "ready_now",
            QualifiedItemId = Wood, Quantity = 1, EstimatedTicks = 19 * 60 + 30,
            ExpectedEffect = $"spawned_object_stand_tile=21,2;qualified_item_id={Wood};max_movement_tiles=512",
            Parameters = [new() { Name = "stand_tile_x", Value = "21" }, new() { Name = "stand_tile_y", Value = "2" },
                new() { Name = "route_distance_tiles", Value = "19" }, new() { Name = "max_movement_tiles", Value = "512" }]
        };
        var plan = new DailyPlanCompiler().CompileJointRequest(new()
        {
            UseJointCalendar = true, StateHash = snapshot.StateHash, GoalId = "grandpa.maximum_21",
            PlanDayClose = true, CompareOptionalLocalWork = true, RankedEventCandidates = [pickup]
        }, snapshot, 1800, 300, 80, ledger, read);
        Assert.Contains(needed ? "optional_local_production_gap" : "optional_local_detour_deferred",
            Assert.Single(plan.CandidateAudit).Reasons);
        Assert.Equal(needed, plan.Steps.Length > 0);
    }

    [Theory]
    [InlineData(4, 4, -32)]
    [InlineData(451, 450, -3598)]
    public void QuoteReplacesOnlyTheProtectedPartOfAnIndivisibleSale(int sold, int replace, int net)
    {
        var budget = Budget(sold, true, shops: Quotes("ordinary"))!;
        var sale = Trade(2, sold);
        sale.UnitPrice = 2;
        sale.ShopId = "Carpenter";
        var notes = new List<string>();
        budget.Apply("economy.sell_items", [sale], [], notes);
        var detail = Assert.Single(notes);
        Assert.Contains($";sold={sold};replace={replace};settlement=on_sale;", detail);
        Assert.Contains($";replacement_gold={replace * 10};net_vs_keep_gold={net}", detail);
        Assert.False(sale.Available);
        Assert.Equal(sold, sale.Quantity);
    }

    [Theory]
    [InlineData("low_stock")]
    [InlineData("non_gold_sale")]
    public void OneAffordableUnitDoesNotProveTheWholeReplacement(string scenario)
    {
        var budget = Budget(4, true, shops: Quotes(scenario))!;
        var sale = Trade(2, 4);
        sale.UnitPrice = 2;
        sale.ShopId = "Carpenter";
        var notes = new List<string>();
        budget.Apply("economy.sell_items", [sale], [], notes);
        Assert.Contains("replacement_quote=unknown", Assert.Single(notes));
        Assert.False(sale.Available);
    }

    [Theory]
    [InlineData("ordinary")]
    [InlineData("barter")]
    [InlineData("random")]
    [InlineData("no_stock")]
    [InlineData("currency")]
    [InlineData("quality")]
    [InlineData("bundle")]
    [InlineData("wrong_item")]
    [InlineData("side_effect")]
    [InlineData("unknown")]
    public void NextDayShipmentDoesNotAssumeAnUnprovenReplacement(string scenario)
    {
        var budget = Budget(4, true, shops: Quotes(scenario))!;
        var unit = Trade(2, 1);
        unit.UnitPrice = 2;
        var notes = new List<string>();
        budget.Apply(Ship, [unit], [], notes);
        var detail = Assert.Single(notes);
        Assert.Contains("settlement=next_day", detail);
        if (scenario == "ordinary")
            Assert.Contains("replacement_gold=10;net_vs_keep_gold=-8", detail);
        else
            Assert.Contains("replacement_quote=unknown", detail);
        Assert.False(unit.Available);
    }

    private static JsonElement Quotes(string scenario)
    {
        var entry = new
        {
            qualified_item_id = scenario == "wrong_item" ? "(O)390" : Wood,
            price = 10, total_price_for_one_purchase = 10, currency = 0, currency_balance = scenario == "stale_balance" ? 501 : 500,
            quality = scenario == "quality" ? 1 : 0, stack = scenario == "bundle" ? 5 : 1,
            can_buy_item = true, can_afford_one_with_currency = true, could_inventory_accept = true,
            executor_purchase_preview_enabled = true, stochastic_projection = scenario == "random",
            action_on_purchase_count = scenario == "side_effect" ? 1 : 0,
            trade_item = scenario == "barter" ? "CalicoEgg" : null,
            is_recipe = false, action_when_purchased_may_discard_or_mutate = false,
            stock = scenario switch { "no_stock" => 0, "low_stock" => 3, _ => 500 }, infinite_stock = false
        };
        var shop = new
        {
            shop_id = "Carpenter", currency = scenario == "currency" ? "2" : "0",
            sale_preview = new
            {
                shop_id = "Carpenter", currency = scenario == "non_gold_sale" ? 2 : 0,
                executor_sale_preview_enabled = true
            },
            stock_preview = new
            {
                shop_id = "Carpenter", currency = 0, executor_purchase_preview_enabled = true, entries = new[] { entry }
            }
        };
        return JsonSerializer.SerializeToElement(new
        {
            status = scenario == "unknown" ? "unavailable" : "available", value = new { shops = new[] { shop } }
        });
    }

    [Theory]
    [InlineData(449, true, false)]
    [InlineData(450, true, false)]
    [InlineData(451, true, true)]
    [InlineData(445, false, false)]
    [InlineData(446, false, true)]
    public void OnlyUsableChestSupplyCountsAndShopCannotShrinkStack(int count, bool locked, bool spare)
    {
        var budget = Budget(count, locked)!;
        var unit = Trade(2, 1);
        budget.Apply(Ship, [unit], [], []);
        Assert.Equal(spare, unit.Available);
        var routes = new[] { Trade(2, count), Trade(2, count) };
        var economic = new EconomicCandidate { Available = true, QualifiedItemId = Wood, SlotIndex = 2, Quantity = count };
        var notes = new List<string>();
        budget.Apply("economy.sell_items", routes, [economic], notes);
        Assert.Single(notes);
        Assert.All(routes, sale =>
        {
            Assert.False(sale.Available);
            Assert.Equal(count, sale.Quantity);
        });
        Assert.False(economic.Available);
    }

    [Theory]
    [InlineData(450, 1)]
    [InlineData(1, 450)]
    public void SingleSurplusIsNotSpentOnBothStacks(int first, int second)
    {
        var budget = Budget(first, true, second)!;
        var rows = new[] { Trade(2, 1, true), Trade(3, 1, true) };
        budget.Apply(Ship, rows, [], []);
        var spare = Assert.Single(rows.Where(r => r.Available));
        Assert.Equal(first == 1 ? 2 : 3, spare.SlotIndex);
        Assert.Empty(spare.Parameters);
    }

    [Fact]
    public void OnlyActualFirstShipmentBindingCanSpendOneProtectedUnit()
    {
        var budget = Budget(2, true, 2)!;
        var rows = new[] { Trade(2, 1, true), Trade(3, 1, true) };
        budget.Apply(Ship, rows, [], []);
        var marked = Assert.Single(rows.Where(r => r.Available));
        var candidate = new PolicyEventCandidatePrediction
            { CandidateId = "wood", OptionId = Ship, Parameters = marked.Parameters };
        var resolver = new GrandpaDailySubgoalResolver();
        var result = new GrandpaDailySubgoalResolution
        {
            GoalResolution = new() { Status = "resolved", DirectionId = "earn_money", BoundCandidateIds = ["wood"] },
            BoundCandidates = [candidate]
        };
        Assert.Empty(resolver.ApplyBindingProvenance([candidate], result));
        result.GoalResolution.DirectionId = "complete_full_shipment";
        Assert.Single(resolver.ApplyBindingProvenance([candidate], result));
        result.GoalResolution.BoundCandidateIds = ["other"];
        Assert.Empty(resolver.ApplyBindingProvenance([candidate], result));
    }

    [Fact]
    public void ChestStockCommittedElsewhereDoesNotReleaseBagMaterials()
    {
        var budget = Budget(446, false, reserved: 1)!;
        var unit = Trade(2, 1);
        budget.Apply(Ship, [unit], [], []);
        Assert.False(unit.Available);
    }

    [Fact]
    public void PendingUpgradeNoLongerNeedsMaterials()
    {
        Assert.Null(Budget(10, true, days: 2));
    }

    [Fact]
    public void StorageRecipeCountsOnlyWhileAcquisitionRequired()
    {
        var snapshot = StorageCraftingMainlineTests.Snapshot();
        var storage = new StorageExpansionDemandResult { Status = "available", AcquisitionRequired = true };
        var need = Assert.Single(TeacherProductionDemand.Read(snapshot, new(), storage));
        Assert.Equal(Wood, need.Item);
        Assert.Equal(50L, need.Quantity);
        storage.AcquisitionRequired = false;
        Assert.Empty(TeacherProductionDemand.Read(snapshot, new(), storage));
    }

    private static EventCandidate Trade(int slot, int quantity, bool first = false) => new()
    {
        QualifiedItemId = Wood, SlotIndex = slot, Quantity = quantity, Available = true,
        FullShipmentContributes = first
    };

    private static TeacherProductionTradeBudget? Budget(int count, bool locked, int second = 0, int days = -1,
        int reserved = 0, JsonElement? shops = null, bool development = false)
    {
        var (snapshot, ledger) = Stock(count, locked, second, days, reserved, shops, development);
        return TeacherProductionTradeBudget.Create(snapshot, ledger, null);
    }

    private static (SnapshotEnvelope Snapshot, StrategyCommitmentLedger Ledger) Stock(
        int count, bool locked, int second = 0, int days = -1, int reserved = 0,
        JsonElement? shops = null, bool development = false)
    {
        var snapshot = MaterialTransferTestFixture.Snapshot(locked);
        if (shops.HasValue)
            snapshot.State["locations"] = JsonSerializer.SerializeToElement(new { shops = shops.Value });
        snapshot.SaveId = new() { Status = FieldStatus.Available, Value = "test" };
        snapshot.PlayerId = new() { Status = FieldStatus.Available, Value = "1" };
        var farm = JsonSerializer.SerializeToNode(snapshot.State["farm"])!;
        var nodes = farm["material_inventory_graph"]!["value"]!["inventory_nodes"]!;
        var slots = nodes[0]!["slots"]!.AsArray();
        slots[0]!["qualified_item_id"] = Wood;
        slots[0]!["stack"] = count;
        if (second > 0)
        {
            var extra = slots[0]!.DeepClone();
            extra["slot_index"] = 3;
            extra["stack"] = second;
            slots.Add(extra);
        }
        nodes[1]!["slots"]![0]!["qualified_item_id"] = Wood;
        snapshot.State["farm"] = JsonSerializer.SerializeToElement(farm);
        static object Field(object value) => new { status = "available", value };
        snapshot.State["player"] = JsonSerializer.SerializeToElement(new
        {
            farmhouse_upgrade_level = Field(0), days_until_farmhouse_upgrade = Field(days),
            money = Field(500),
            inventory = Field(development ? new[] { new { slot_index = 2, qualified_item_id = Wood,
                stack = count, quality = 0, context_tags = new[] { "category_building_resources" } } } : [])
        });
        snapshot.State["world_progress"] = JsonSerializer.SerializeToElement(new
        {
            marriage_house = Field(new
            {
                farmhouse_upgrade_level = 0, days_until_farmhouse_upgrade = days,
                house_upgrade = new
                {
                    level_before = 0, level_after = 1, price = 10000, required_item_id = Wood,
                    required_item_count = 450, inventory_item_count = count + second, construction_days = 3,
                    action_status = "insufficient_money"
                }
            })
        });
        snapshot.StateHash = SnapshotHash.ComputeStateHash(snapshot.State);
        var ledger = new StrategyCommitmentLedger
            { LedgerId = "test", SaveId = "test", PlayerId = "1", SourceStateHash = snapshot.StateHash };
        if (reserved > 0)
            ledger.MaterialReservations = [new()
            {
                ReservationId = "other-task", Status = StrategyCommitmentStatuses.Active, NodeId = "chest:Farm:4,5",
                SlotIndex = 0, QualifiedItemId = Wood, Quantity = reserved
            }];
        return (snapshot, ledger);
    }
}
