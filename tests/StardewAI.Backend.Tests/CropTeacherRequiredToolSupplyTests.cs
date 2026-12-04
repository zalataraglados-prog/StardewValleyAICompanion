using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Core.Execution;
using StardewAI.Core.Tests;
using StardewAI.Core.Strategy;
using StardewAI.GoalConditionedBootstrap;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed class CropTeacherRequiredToolSupplyTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Fact]
    public void MissingHoeIsPreparationNotPermissionToTill()
    {
        var plan = Site("till_soil_required_hoe_missing");
        Assert.Equal("hoe", CropTeacherRequiredToolSupply.MissingSiteTool(plan));
        Assert.Throws<InvalidDataException>(() => MoneyRevenueCropSitePreparationPlanBuilder.SelectNextExecutableStep(plan));
        plan.Steps = plan.Steps.Append(plan.Steps[0] with { PlanStatus = "direct_till_ready" }).ToArray();
        Assert.Null(CropTeacherRequiredToolSupply.MissingSiteTool(plan));
        Assert.Null(CropTeacherRequiredToolSupply.MissingSiteTool(Site("till_soil_required_hoe_missing", "till_soil_insufficient_stamina")));
        Assert.Null(CropTeacherRequiredToolSupply.MissingSiteTool(new()));
    }

    [Fact]
    public void OwnedHoeUsesOriginalPreparedTransferLeaseAndCompiler()
    {
        var (snapshot, ledger) = Source();
        var result = CropTeacherRequiredToolSupply.SelectTransfer(snapshot, ledger, "hoe");
        Assert.True(CropSaleStockTransferLeaseContract.IsLeaseRequest(result.Request));
        var prepared = new ReservationPortfolioLedgerService().Commit(ledger, snapshot, result.Request, ledger.UpdatedAt);
        Assert.True(prepared.Accepted, string.Join(",", prepared.Errors));
        Assert.True(CropSaleStockTransferLeaseContract.IsBound(prepared.Ledger!));
        var queue = new ActionQueueCompiler().Compile(result.Plan, snapshot, prepared.Ledger);
        Assert.True(queue.Status == "pending", JsonSerializer.Serialize(queue, Json));
        Assert.Equal("executor.transfer_material", Assert.Single(queue.Items).OptionId);
        Assert.True(new ActionQueueDispatchReadinessService().Evaluate(queue, queue.Items[0], prepared.Ledger!, snapshot.StateHash).Ready);
        Assert.Contains("dispatch_material_transfer_state_hash_drifted",
            new ActionQueueDispatchReadinessService().Evaluate(queue, queue.Items[0], prepared.Ledger!, "after-an-extra-move").BlockingReasons);
        Assert.Equal(result.Candidate.EstimatedTicks > 0, result.Plan.Steps[0].EstimatedMinutes > 0);
        Assert.Equal("(T)Hoe", result.Request.MaterialTransferPreparation!.Intent.QualifiedItemId);
        Assert.Equal(0, ledger.Revision);
        Assert.Empty(ledger.MaterialReservations);
        Assert.Null(ledger.PreparedMaterialTransfer);
        Assert.Null(CropSaleStockTransferPreparation.Create(snapshot, ledger,
            MaterialTransferIntentBinder.ToParameters(result.Request.MaterialTransferPreparation.Intent), out _));
    }

    [Theory]
    [InlineData("locked")]
    [InlineData("unauthorized")]
    [InlineData("full")]
    [InlineData("reserved")]
    [InlineData("wrong_type")]
    [InlineData("different_location")]
    [InlineData("deadline")]
    [InlineData("already_held")]
    [InlineData("wrong_source")]
    public void OriginalPhysicalResourceAndTimeGuardsRemain(string change)
    {
        var (snapshot, ledger) = Source((graph, s, l) =>
        {
            var chest = graph.InventoryNodes.Single(row => row.NodeId == "chest:Farm:4,5");
            var player = graph.InventoryNodes.Single(row => row.NodeId == "player:1");
            switch (change)
            {
                case "locked": graph.AccessPoints.Single(row => row.NodeId == chest.NodeId).LockedByOtherPlayer = true; break;
                case "unauthorized": chest.ActorUseAuthorized = false; break;
                case "full": player.Capacity = 1; player.Slots = new[] { new MaterialInventorySlot
                    { SlotIndex = 0, QualifiedItemId = "(O)390", RuntimeType = "StardewValley.Object", Stack = 999, MaximumStackSize = 999 } }; break;
                case "reserved": l.MaterialReservations = new[] { new MaterialReservation
                    { ReservationId = "other-task", SourceDecisionId = "other", SourceStateHash = "source", GoalId = "other",
                        OwnerPlayerId = 1, NodeId = chest.NodeId, SlotIndex = 0, QualifiedItemId = "(T)Hoe", Quantity = 1 } }; break;
                case "wrong_type": chest.Slots[0].RuntimeType = "StardewValley.Object"; break;
                case "different_location": chest.LocationId = "FarmHouse"; break;
                case "deadline": s.InGameTime.Value = 1900; s.State["time"] = JsonSerializer.SerializeToElement(new
                    { time = new { value = 1900, status = "available" } }); break;
                case "already_held": player.Slots = new[] { chest.Slots[0] }; break;
                case "wrong_source": l.SourceStateHash = "another-source"; break;
            }
        });
        Assert.Throws<InvalidDataException>(() => CropTeacherRequiredToolSupply.SelectTransfer(snapshot, ledger, "hoe"));
        Assert.Null(ledger.PreparedMaterialTransfer);
    }

    private static MoneyRevenueCropSitePreparationPlan Site(params string[] reasons) => new()
    {
        Steps = new[] { new MoneyRevenueCropSitePreparationStep(1, 1, "ready_to_till", "blocked", "", "",
            Array.Empty<SmallModelActionParameter>(), "", reasons) }
    };

    private static (SnapshotEnvelope Snapshot, StrategyCommitmentLedger Ledger) Source(
        Action<MaterialInventoryGraph, SnapshotEnvelope, StrategyCommitmentLedger>? change = null)
    {
        var snapshot = MaterialTransferTestFixture.Snapshot(locked: false);
        snapshot.SaveId = new() { Status = FieldStatus.Available, Value = "save" };
        snapshot.PlayerId = new() { Status = FieldStatus.Available, Value = "1" };
        snapshot.InGameTime = new() { Status = FieldStatus.Available, Value = 900 };
        snapshot.State["time"] = JsonSerializer.SerializeToElement(new { time = new { value = 900, status = "available" } });
        var farm = JsonNode.Parse(snapshot.State["farm"].GetRawText())!.AsObject();
        var graph = farm["material_inventory_graph"]!["value"]!.Deserialize<MaterialInventoryGraph>(Json)!;
        foreach (var node in graph.InventoryNodes) node.OwnerPlayerId = 1;
        graph.InventoryNodes.Single(row => row.NodeId == "chest:Farm:4,5").Slots = new[] { new MaterialInventorySlot
            { SlotIndex = 0, QualifiedItemId = "(T)Hoe", RuntimeType = "StardewValley.Tools.Hoe", Stack = 1, MaximumStackSize = 1 } };
        var ledger = new StrategyCommitmentLedger { LedgerId = "strategy-ledger:save:1", SaveId = "save", PlayerId = "1" };
        change?.Invoke(graph, snapshot, ledger);
        farm["material_inventory_graph"]!["value"] = JsonSerializer.SerializeToNode(graph, Json);
        snapshot.State["farm"] = JsonSerializer.SerializeToElement(farm, Json);
        snapshot.StateHash = SnapshotHash.ComputeStateHash(snapshot.State);
        if (ledger.SourceStateHash != "another-source") ledger.SourceStateHash = snapshot.StateHash;
        return (snapshot, ledger);
    }
}
