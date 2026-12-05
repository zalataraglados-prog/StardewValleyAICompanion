using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Goals;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Contracts.Training;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Strategy;
using StardewAI.Core.Training;
using StardewAI.GoalConditionedBootstrap;

namespace StardewAI.Core.Tests;

public sealed partial class GrandpaDirectionDailyCandidateBindingTests
{
    [Theory]
    [InlineData(1, 0)]
    [InlineData(2, 1)]
    [InlineData(5, 3)]
    [InlineData(999, 0)]
    [InlineData(999, 998)]
    public void SalePreparationBindingRetainsTheProducersUnreservedQuantity(int stack, int reserved)
    {
        var (snapshot, ledger) = ReservedSalePreparationSource(stack, reserved);
        var availability = new CandidateOptionAvailabilityEvaluator().Evaluate(snapshot,
            ["economy.sell_items"], commitmentLedger: ledger);
        var ranked = new EventCandidateRanker().Rank(new(), availability);
        var candidate = Assert.Single(ranked);
        Assert.Equal("route_connector_tile", candidate.Kind);
        Assert.Equal(stack - reserved, candidate.Quantity);
        var request = new GrandpaDirectionBindingRequest
        {
            StateHash = snapshot.StateHash, DirectionId = "earn_money", RankedCandidates = ranked
        };
        var sourceBefore = JsonSerializer.Serialize(snapshot, JsonOptions);
        var ledgerBefore = JsonSerializer.Serialize(ledger, JsonOptions);
        var binding = new GrandpaDirectionDailyCandidateBinding();
        Assert.Equal(reserved == 0 ? "ready" : "blocked", binding.Bind(request, snapshot).BindingStatus);
        var result = binding.Bind(request, snapshot, ledger);
        Assert.True(result.BindingStatus == "ready", string.Join(";", result.BlockReasons));
        Assert.Equal(stack - reserved, Assert.Single(result.BoundCandidates).Quantity);
        var resolved = new GrandpaDailySubgoalResolver().ResolveWithBinding(snapshot,
            GrandpaEvaluationGoalDefinition.StrategicGoal, ranked, Array.Empty<string>(), ledger);
        Assert.Equal("resolved", resolved.GoalResolution.Status);
        Assert.Equal("earn_money", resolved.GoalResolution.DirectionId);
        Assert.Equal(sourceBefore, JsonSerializer.Serialize(snapshot, JsonOptions));
        Assert.Equal(ledgerBefore, JsonSerializer.Serialize(ledger, JsonOptions));
    }

    [Theory]
    [InlineData("quantity")]
    [InlineData("continuation")]
    [InlineData("stale-ledger")]
    [InlineData("fully-reserved")]
    public void SalePreparationBindingStillRejectsChangedOrUnavailableStock(string fault)
    {
        var (snapshot, ledger) = ReservedSalePreparationSource();
        var ranked = new EventCandidateRanker().Rank(new(), new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, ["economy.sell_items"], commitmentLedger: ledger));
        var candidate = Assert.Single(ranked);
        if (fault == "quantity") candidate.Quantity = 5;
        if (fault == "continuation")
            Assert.Single(candidate.Parameters.Where(row => row.Name == "continuation.quantity")).Value = "5";
        if (fault == "stale-ledger") ledger.SourceStateHash = new string('0', 64);
        if (fault == "fully-reserved") ledger.MaterialReservations[0].Quantity = 5;
        var result = new GrandpaDirectionDailyCandidateBinding().Bind(new()
        {
            StateHash = snapshot.StateHash, DirectionId = "earn_money", RankedCandidates = ranked
        }, snapshot, ledger);
        Assert.Equal("blocked", result.BindingStatus);
    }

    private static (SnapshotEnvelope, StrategyCommitmentLedger) ReservedSalePreparationSource(int stack = 5, int reserved = 3)
    {
        var snapshot = GrandpaSnapshot();
        var preview = CandidateOptionAvailabilityEvaluatorTests.SellPreviewSnapshot("""
            {"slot_index":0,"item_id":"24","qualified_item_id":"(O)24","stack":5,
             "quality":0,"is_empty":false,"sell_to_store_price":35,"category":-75,
             "context_tags":["category_vegetable"],"protected_from_auto_sell":false}
            """);
        foreach (var section in preview.State)
        {
            var merged = snapshot.State.TryGetValue(section.Key, out var existing)
                ? JsonNode.Parse(existing.GetRawText())!.AsObject() : new JsonObject();
            foreach (var field in JsonNode.Parse(section.Value.GetRawText())!.AsObject())
                merged[field.Key] = field.Value!.DeepClone();
            snapshot.State[section.Key] = JsonSerializer.SerializeToElement(merged);
        }
        snapshot.SaveId.Value = "test-sale-binding"; snapshot.SaveId.Status = FieldStatus.Available;
        snapshot.PlayerId.Value = "1"; snapshot.PlayerId.Status = FieldStatus.Available;
        var player = JsonNode.Parse(snapshot.State["player"].GetRawText())!;
        player["inventory"]!["value"]![0]!["stack"] = stack;
        snapshot.State["player"] = JsonSerializer.SerializeToElement(player);
        var graph = new MaterialInventoryGraph { PlayerId = 1, PhysicalInventoryCount = 1, InventoryNodes = [new()
        {
            NodeId = "player:1", InventoryKind = "player_inventory", OwnerPlayerId = 1,
            ActorUseAuthorized = true, SupplyState = "available", LocationId = "FarmHouse", Slots = [new()
            {
                SlotIndex = 0, QualifiedItemId = "(O)24", ItemId = "24", Stack = stack, Quality = 0,
                MaximumStackSize = 999, RuntimeType = "StardewValley.Object"
            }]
        }] };
        var farm = JsonNode.Parse(snapshot.State["farm"].GetRawText())!.AsObject();
        farm["material_inventory_graph"] = JsonSerializer.SerializeToNode(new { status = "available", value = graph }, JsonOptions);
        snapshot.State["farm"] = JsonSerializer.SerializeToElement(farm);
        snapshot.StateHash = SnapshotHash.ComputeStateHash(snapshot.State);
        const string producer = "declared-sale-binding";
        var item = snapshot.State["player"].GetProperty("inventory").GetProperty("value")[0];
        var ledger = new StrategyCommitmentLedger
        {
            SaveId = snapshot.SaveId.Value, PlayerId = "1", SourceStateHash = snapshot.StateHash,
            MaterialReservations = [new()
            {
                ReservationId = CropSaleStockReservationContract.ReservationId(producer, 0), SourceDecisionId = producer,
                GoalId = "earn_money", OwnerPlayerId = 1, NodeId = "player:1", SlotIndex = 0,
                QualifiedItemId = "(O)24", Quantity = reserved, Status = StrategyCommitmentStatuses.Active,
                Purpose = CropSaleStockReservationContract.TransferablePurpose("declared-crop", "declared-wave",
                    MoneyRevenueCropRetentionAccount.InventoryIdentity(item), 0)
            }]
        };
        if (reserved == 0) ledger.MaterialReservations = [];
        return (snapshot, ledger);
    }
}
