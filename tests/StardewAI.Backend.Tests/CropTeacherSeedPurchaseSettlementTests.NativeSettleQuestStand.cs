using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Core.Training;
using StardewAI.GoalConditionedBootstrap;
using StardewAI.Testing;

namespace StardewAI.Backend.Tests;

public sealed partial class CropTeacherSeedPurchaseSettlementTests
{
    [Theory]
    [InlineData(false, false, "")]
    [InlineData(true, false, "")]
    [InlineData(false, true, "")]
    [InlineData(true, true, "")]
    [InlineData(false, true, "accepted")]
    [InlineData(false, true, "other-offer")]
    [InlineData(false, true, "reward")]
    [InlineData(true, true, "reward", true)]
    [InlineData(true, true, "", true)]
    [InlineData(false, false, "", true)]
    [InlineData(false, true, "can-accept")]
    [InlineData(false, true, "fingerprint")]
    [InlineData(false, true, "unavailable")]
    [InlineData(false, false, "unexpected-availability")]
    [InlineData(false, false, "invalid-stand")]
    [InlineData(false, true, "extra-reason")]
    [InlineData(false, false, "unrelated-reason")]
    [InlineData(true, false, "missing-reason")]
    [InlineData(false, true, "status")]
    [InlineData(true, true, "menu")]
    [InlineData(false, false, "missing-coordinate")]
    [InlineData(false, false, "board")]
    [InlineData(false, false, "currency")]
    [InlineData(false, false, "position")]
    [InlineData(false, false, "short-ticks")]
    public async Task NativeSettleQuestStandRequiresSameOfferAndExactControl(
        bool reachableBefore, bool offer, string fault, bool atHome = false)
    {
        using var f = new OwnedRouteFixture(prepareSource: source =>
        {
            PrepareNativeSettleSource(source);
            if (atHome)
            {
                ChangeState(source.Before, "player", p => p["location_id"]!["value"] = "FarmHouse");
                ChangeState(source.Before, "current_location", l => l["map"]!["value"]!["id"] = "FarmHouse");
                ChangeState(source.Before, "farm", farm =>
                    farm["material_inventory_graph"]!["value"]!["inventory_nodes"]![0]!["location_id"] = "FarmHouse");
            }
            source.Before.State.TryAdd("quests", JsonSerializer.SerializeToElement(new JsonObject()));
            ChangeState(source.Before, "quests", node => node["daily_quest_offer"] = Board(reachableBefore));
        });
        var preparation = OpenNativeSettlePreparation(f, await BuildNativeSettlePreparation(f));
        var transition = CreateNativeSettleTransition(f, fault == "currency" ? "resources" : fault);
        var after = JsonSerializer.Deserialize<SnapshotEnvelope>(File.ReadAllText(f.AfterPath), JsonOptions)!;
        ChangeState(after, "quests", node =>
        {
            var board = Board(!reachableBefore);
            var view = board["value"]!;
            switch (fault)
            {
                case "accepted": view["accepted_daily_quest"] = true; break;
                case "other-offer": view["quest"]!["id"] = 8; break;
                case "reward": view["quest"]!["money_reward"] = 200; break;
                case "can-accept": view["can_accept"] = false; break;
                case "fingerprint": view["offer_fingerprint"] = "changed"; break;
                case "unavailable": view["available"] = false; break;
                case "unexpected-availability": view["available"] = true; break;
                case "invalid-stand": view["stand_tile_x"] = 43; break;
                case "missing-coordinate": view.AsObject().Remove("stand_tile_y"); break;
                case "board": view["board_action_raw"] = "Billboard 2"; break;
                case "extra-reason": view["blocked_diagnostics"]!.AsArray().Add("daily_quest_board_stand_tile_unavailable"); break;
                case "unrelated-reason": view["blocked_diagnostics"]!.AsArray().Add("daily_quest_description_missing"); break;
                case "missing-reason": view["blocked_diagnostics"]!.AsArray().RemoveAt(1); break;
                case "status": view["status"] = "blocked"; break;
                case "menu": view["menu_clear"] = false; break;
            }
            node["daily_quest_offer"] = board;
        });
        RewriteSupportingRouteAfter(transition, after);
        if (atHome)
        {
            var queue = JsonSerializer.Deserialize<ActionQueueEnvelope>(File.ReadAllText(f.QueuePath), JsonOptions)!;
            _ = MoneyCropTeacherFixture.Create<object>("VerifyControlRouteCase", f.Source.RuntimePath,
                "live-snapshots", f.Source.Before, after, queue, NativeControlSettleRecovery.CandidateId, fault.Length == 0);
        }
        if (fault.Length != 0)
        {
            Assert.Throws<InvalidDataException>(() => preparation.VerifyTransition(transition));
            return;
        }
        Assert.Equal(atHome, preparation.VerifyTransition(transition).RouteTargetReached);
        Assert.Single(MoneyRevenueCropNativeLifecycleProofBuilder.VerifyNativeObservedControlTail(
            transition.BeforeSnapshotPath, [transition], transition.AfterSnapshotPath));

        JsonObject Board(bool reachable) => new()
        {
            ["status"] = "available",
            ["value"] = new JsonObject
            {
                ["board_location_id"] = "Town", ["board_action_raw"] = "Billboard 3",
                ["board_action_tile_x"] = 42, ["board_action_tile_y"] = 56,
                ["stand_tile_x"] = reachable ? 42 : null, ["stand_tile_y"] = reachable ? 57 : null,
                ["menu_clear"] = true, ["status"] = offer && reachable ? "ready" : "blocked",
                ["blocked_diagnostics"] = (offer, reachable) switch
                {
                    (true, true) => new JsonArray(),
                    (true, false) => new JsonArray("daily_quest_board_stand_tile_unavailable"),
                    (false, true) => new JsonArray("daily_quest_offer_missing"),
                    _ => new JsonArray("daily_quest_offer_missing", "daily_quest_board_stand_tile_unavailable")
                },
                ["available"] = offer && reachable, ["can_accept"] = offer, ["accepted_daily_quest"] = false,
                ["offer_fingerprint"] = offer ? "same" : "",
                ["quest"] = offer ? new JsonObject { ["id"] = 7, ["money_reward"] = 100 } : null
            }
        };
    }
}
