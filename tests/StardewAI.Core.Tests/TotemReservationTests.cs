using System.Text.Json;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Core.Execution;
using StardewAI.Core.Strategy;

namespace StardewAI.Core.Tests;

public sealed class TotemReservationTests
{
    [Theory]
    [InlineData("681", "Farm", 0, 0)]
    [InlineData("TreasureTotem", "Farm", 0, 0)]
    [InlineData("688", "Farm", 48, 7)]
    [InlineData("689", "Mountain", 31, 20)]
    [InlineData("690", "Beach", 20, 4)]
    [InlineData("261", "Desert", 35, 43)]
    [InlineData("886", "IslandSouth", 11, 11)]
    public void CalibrationChecksOneExactTotemAgainstCurrentClaims(string id, string destination, int x, int y)
    {
        var s = id switch
        {
            "681" => RainTotemMainlineTests.Snapshot("Farm", "Default", "", "Default"),
            "TreasureTotem" => TreasureTotemMainlineTests.Snapshot(),
            _ => WarpTotemMainlineTests.Snapshot(id, destination, destination, x, y)
        };
        s.SaveId = new() { Status = "available", Value = "totem" };
        s.PlayerId = new() { Status = "available", Value = "123" };
        var slots = s.State["player"].GetProperty("inventory").GetProperty("value");
        s.State["farm"] = JsonSerializer.SerializeToElement(new { material_inventory_graph = new { status = "available",
            value = new { schema_version = "material_inventory_graph.v1", status = "available", player_id = 123,
                inventory_nodes = new[] { new { node_id = "player:123", inventory_kind = "player_inventory",
                    owner_player_id = 123, supply_state = "available", actor_use_authorized = true, slots } } } } });
        s.StateHash = SnapshotHash.ComputeStateHash(s.State);
        var request = id switch
        {
            "681" => RainTotemMainlineTests.Request(s, "Farm", "Default", "", "Default"),
            "TreasureTotem" => TreasureTotemMainlineTests.Request(s),
            _ => WarpTotemMainlineTests.Request(s, id, destination, destination, x, y)
        };
        var compiler = new ActionQueueCompiler();
        var queue = compiler.Compile(request, s);
        Assert.Equal("pending", queue.Status);
        var item = Assert.Single(queue.Items);
        var service = new MaterialReservationLedgerService();
        var guard = new ActionQueueDispatchReadinessService();
        var partial = Reserve(null, 1);
        Check(partial, true);
        Check(Reserve(partial, 1), false);
        Check(Reserve(null, 2), false);

        StrategyCommitmentLedger Reserve(StrategyCommitmentLedger? ledger, int count)
        {
            var claim = service.Upsert(ledger, s, new()
            {
                StateHash = s.StateHash, ExpectedLedgerRevision = ledger?.Revision ?? 0,
                ReservationId = ledger is null ? "first" : "next", SourceDecisionId = "other",
                GoalId = "other", Purpose = "trade", NodeId = "player:123", SlotIndex = 2,
                QualifiedItemId = "(O)" + id, Quantity = count
            }, s.RealTimestamp);
            Assert.True(claim.Accepted, string.Join(",", claim.Errors));
            return claim.Ledger!;
        }
        void Check(StrategyCommitmentLedger ledger, bool allowed)
        {
            Assert.Equal(allowed, compiler.Compile(request, s, ledger).Status == "pending");
            Assert.Equal(allowed, guard.Evaluate(queue, item, ledger, s.StateHash, s).Ready);
        }
    }
}
