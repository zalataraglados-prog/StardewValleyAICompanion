using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;
using StardewAI.Core.Infrastructure;
using StardewAI.Testing;
using static StardewAI.Backend.Tests.NativeServiceRouteFixture;

namespace StardewAI.Backend.Tests;

public sealed class NativeManorWalletRouteTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CrossingTheManorDoorOnlyChangesAccessToTheLedger(bool entering)
    {
        var before = Source(!entering);
        var after = Cross(before, entering);
        var original = JsonSerializer.Serialize(new[] { before, after });
        Assert.True(Matches(before, after));
        Assert.Equal(original, JsonSerializer.Serialize(new[] { before, after }));
    }

    [Theory]
    [InlineData("schema")]
    [InlineData("action")]
    [InlineData("projection")]
    [InlineData("policy")]
    [InlineData("endpoint")]
    [InlineData("map")]
    public void MatchingButUnsupportedLedgerViewsAreNeverNormalized(string fault)
    {
        var before = Source(true);
        var after = Cross(before, false);
        foreach (var frame in new[] { before, after })
        {
            var player = JsonNode.Parse(frame.State["player"].GetRawText())!.AsObject();
            var wallet = player["multiplayer_wallet"]!["value"]!;
            switch (fault)
            {
                case "schema": wallet["schema_version"] = "multiplayer_wallet.v2"; break;
                case "action": wallet["ledger_action_tiles"]![0]!["action_raw"] = "Shop"; break;
                case "projection": wallet["projection_status"] = "partial"; break;
                case "policy": wallet["invocation_policy"] = "automatic"; break;
                case "endpoint": wallet["location_id"] = "Farm"; break;
                case "map": if (frame == after) player["location_id"]!["value"] = "Farm"; break;
            }
            frame.State["player"] = JsonSerializer.SerializeToElement(player);
            frame.StateHash = SnapshotHash.ComputeStateHash(frame.State);
        }
        Assert.False(Matches(before, after));
    }

    [Theory]
    [InlineData("missing_wallet")]
    [InlineData("missing_flag")]
    [InlineData("missing_ledger")]
    [InlineData("unreadable")]
    [InlineData("wrong_map")]
    [InlineData("wrong_flag")]
    [InlineData("wrong_service")]
    [InlineData("wrong_schema")]
    [InlineData("wrong_policy")]
    [InlineData("wrong_version")]
    [InlineData("money")]
    [InlineData("slots")]
    [InlineData("fingerprint")]
    [InlineData("recipient")]
    [InlineData("mode")]
    [InlineData("gifted")]
    [InlineData("unknown")]
    [InlineData("unrelated")]
    [InlineData("unverified")]
    [InlineData("stale")]
    [InlineData("wrong_tick")]
    [InlineData("wrong_source")]
    [InlineData("wrong_action")]
    public void LedgerAccessCannotHideOtherChangesOrReplaceAnObservedDoorCrossing(string fault)
    {
        var before = Source(true);
        var after = Cross(before, false);
        var player = JsonNode.Parse(after.State["player"].GetRawText())!.AsObject();
        var envelope = player["multiplayer_wallet"]!;
        var wallet = envelope["value"]!.AsObject();
        switch (fault)
        {
            case "missing_wallet": player.Remove("multiplayer_wallet"); break;
            case "missing_flag": wallet.Remove("is_current_location"); break;
            case "missing_ledger": wallet["ledger_action_tiles"] = new JsonArray(); break;
            case "unreadable": envelope["status"] = "unavailable"; break;
            case "wrong_map": player["location_id"]!["value"] = "ManorHouse"; break;
            case "wrong_flag": wallet["is_current_location"] = true; break;
            case "wrong_service": wallet["service_status"] = "blocked_ledger_book_action_missing"; break;
            case "wrong_schema": wallet["schema_version"] = "multiplayer_wallet.v2"; break;
            case "wrong_policy": wallet["invocation_policy"] = "automatic"; break;
            case "wrong_version": after.GameVersion = "1.6.16"; break;
            case "money": player["money"]!["value"] = 21; break;
            case "slots": player["inventory"]!["value"]!.AsArray().Add(1); break;
            case "fingerprint": wallet["projection_fingerprint"] = new string('b', 64); break;
            case "recipient": wallet["recipients"]!.AsArray().Add(1); break;
            case "mode": wallet["pending_transition"] = "separate_tonight"; break;
            case "gifted": wallet["total_money_gifted"] = 1; break;
            case "unknown": wallet["future"] = true; break;
            case "unrelated": player["other_progress"] = true; break;
        }
        after.State["player"] = JsonSerializer.SerializeToElement(player);
        after.StateHash = SnapshotHash.ComputeStateHash(after.State);
        Assert.False(Matches(before, after, fault));
    }

    private static SnapshotEnvelope Source(bool inside)
    {
        var snapshot = MoneyCropTeacherFixture.CreateSnapshot("MoneyCropProductionSnapshot");
        CropTeacherNativeSupportFixture.CompleteResources(snapshot, 20);
        snapshot.GameVersion = "1.6.15";
        SetLocation(snapshot, inside);
        return snapshot;
    }

    private static SnapshotEnvelope Cross(SnapshotEnvelope before, bool inside)
    {
        var next = JsonSerializer.Deserialize<SnapshotEnvelope>(JsonSerializer.Serialize(before))!;
        next.GameTick += 10;
        SetLocation(next, inside);
        return next;
    }

    private static void SetLocation(SnapshotEnvelope snapshot, bool inside)
    {
        var player = JsonNode.Parse(snapshot.State["player"].GetRawText())!.AsObject();
        player["location_id"] = new JsonObject { ["status"] = "available", ["value"] = inside ? "ManorHouse" : "Town" };
        player["multiplayer_wallet"] = JsonNode.Parse("""
            {"status":"available","value":{"schema_version":"multiplayer_wallet.v1","location_id":"ManorHouse",
            "projection_status":"complete_locked_base_1.6.15","invocation_policy":"player_command_only",
            "ledger_action_tiles":[{"tile_x":2,"tile_y":5,"action_raw":"LedgerBook","action_token":"LedgerBook"}],
            "pending_transition":"none","total_money_gifted":0,"recipients":[],"shared_money":20}}
            """);
        var wallet = player["multiplayer_wallet"]!["value"]!;
        wallet["projection_fingerprint"] = new string('a', 64);
        wallet["is_current_location"] = inside;
        wallet["service_status"] = inside ? "ready" : "route_to_manor_house_required";
        snapshot.State["player"] = JsonSerializer.SerializeToElement(player);
        snapshot.StateHash = SnapshotHash.ComputeStateHash(snapshot.State);
    }
}
