using System.Text.Json.Nodes;
using StardewAI.Contracts.State;
using static StardewAI.Backend.Tests.NativeServiceRouteFixture;

namespace StardewAI.Backend.Tests;

public sealed partial class NativeServiceVisitTests
{
    private static SnapshotEnvelope AccessFrame(bool next, bool offer = false, bool shop = false,
        Action<JsonObject>? change = null)
    {
        var s = Frame(Joja, !next ? "Town" : shop ? "JojaMart" : "Forest", next && shop, next ? 110 : 100);
        var daily = new JsonObject
        {
            ["board_location_id"] = "Town", ["board_action_raw"] = "Billboard 3",
            ["board_action_tile_x"] = 42, ["board_action_tile_y"] = 56,
            ["stand_tile_x"] = next ? null : 42, ["stand_tile_y"] = next ? null : 57,
            ["accepted_daily_quest"] = false, ["available"] = offer && !next,
            ["quest"] = offer ? new JsonObject { ["quest_type"] = 3, ["money_reward"] = 90 } : null
        };
        change?.Invoke(daily);
        Edit(s, "quests", q => q["daily_quest_offer"] = new JsonObject { ["status"] = "available", ["value"] = daily });
        return s;
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void QuestStandCanBecomeBlockedDuringAVerifiedCrossing(bool offer, bool shop)
    {
        var before = AccessFrame(false, offer);
        var after = AccessFrame(true, offer, shop);
        Assert.True(Matches(before, after));
        Assert.False(Matches(before, after, "unverified"));
        Assert.False(Matches(before, after, "wrong_source"));
        Assert.False(Matches(before, after, "stale"));
        Assert.False(Matches(before, after, "wrong_action"));
        after.GameTick = 90;
        Assert.True(Matches(after, before));
    }

    [Theory]
    [InlineData("accepted")]
    [InlineData("offer")]
    [InlineData("reward")]
    [InlineData("anchor")]
    [InlineData("action")]
    [InlineData("incomplete")]
    [InlineData("unrelated")]
    [InlineData("far")]
    [InlineData("availability")]
    [InlineData("other_domain")]
    public void QuestStandNeverExcusesChangedProgressOrMalformedAccess(string fault)
    {
        var after = AccessFrame(true, true, change: view =>
        {
            switch (fault)
            {
                case "accepted": view["accepted_daily_quest"] = true; break;
                case "offer": view["quest"] = null; break;
                case "reward": view["quest"]!["money_reward"] = 91; break;
                case "anchor": view["board_action_tile_y"] = 57; break;
                case "action": view["board_action_raw"] = "Billboard 2"; break;
                case "incomplete": view.Remove("stand_tile_x"); break;
                case "unrelated": view["future_obligation"] = true; break;
                case "far": view["stand_tile_x"] = 43; view["stand_tile_y"] = 57; view["available"] = true; break;
                case "availability": view["available"] = true; break;
            }
        });
        if (fault == "other_domain") Edit(after, "player", p => p["money"]!["value"] = 19);
        Assert.False(Matches(AccessFrame(false, true), after));
    }

    [Theory]
    [InlineData("special_order_boards")]
    [InlineData("mailbox_processing")]
    public void OtherQuestStandsMayMoveBesideTheSameActionOnly(string field)
    {
        var mail = field == "mailbox_processing";
        SnapshotEnvelope Make(bool next, bool changed, bool lostAnchor = false)
        {
            var frame = Frame(Joja, next ? "Farm" : "Forest", false, next ? 110 : 100);
            var prefix = mail ? "mailbox_" : "";
            var view = new JsonObject
            {
                [prefix + "location_id"] = mail ? "Farm" : "Town",
                [prefix + "action_raw"] = mail ? "Mailbox" : "SpecialOrders",
                [prefix + "action_tile_x"] = 62, [prefix + "action_tile_y"] = 93,
                ["stand_tile_x"] = next ? 61 : 62, ["stand_tile_y"] = next ? 93 : 94
            };
            if (mail) view["pending_mail_id"] = changed ? "second" : "first";
            else view["accepted_this_cycle"] = changed;
            if (lostAnchor) view[prefix + "action_raw"] = "";
            Edit(frame, "quests", q => q[field] = new JsonObject
            {
                ["status"] = "available", ["value"] = mail ? view : new JsonArray(view)
            });
            return frame;
        }
        Assert.True(Matches(Make(false, false), Make(true, false)));
        Assert.False(Matches(Make(false, false), Make(true, true)));
        Assert.False(Matches(Make(false, false, true), Make(true, false, true)));
    }
}
