using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Contracts.Training;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed class TeacherProductionTradeTests
{
    private const string Wood = "(O)388";
    private const string Ship = "economy.ship_items";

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
        int reserved = 0)
    {
        var snapshot = MaterialTransferTestFixture.Snapshot(locked);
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
            farmhouse_upgrade_level = Field(0), days_until_farmhouse_upgrade = Field(days)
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
        return TeacherProductionTradeBudget.Create(snapshot, ledger, null);
    }
}
