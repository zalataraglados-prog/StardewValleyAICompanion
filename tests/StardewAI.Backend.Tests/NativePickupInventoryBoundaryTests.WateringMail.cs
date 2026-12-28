using System.Text.Json.Nodes;

namespace StardewAI.Backend.Tests;

public sealed partial class NativePickupInventoryBoundaryTests
{
    [Theory]
    [InlineData(true, 99, "robinWell")]
    [InlineData(true, 100, "robinWell")]
    [InlineData(true, 98, null)]
    [InlineData(false, 0, "copperFound%&NL&%")]
    [InlineData(false, 4, "copperFound%&NL&%")]
    public void WateringPickupMailMatchesTheNativeReceiptAndBothViews(bool stone, int prior, string? mail)
    {
        var f = PickupMail(stone, prior, mail);
        var raw = f.Raw();
        var proof = f.Read();
        Assert.True(proof.UnrelatedPersistentStateVerified);
        Assert.False(proof.ResourceCreditAuthorized);
        Assert.Equal(raw, f.Raw());
    }

    [Theory]
    [InlineData("mail_received", "copperFound")]
    [InlineData("mailbox", "copperFound")]
    [InlineData("mail_for_tomorrow", "copperFound")]
    [InlineData("mail_for_tomorrow", "copperFound%&NL&%")]
    [InlineData("mail_for_tomorrow", "robinWell%&NL&%")]
    public void WateringPickupMailAlreadyReceivedOrScheduledIsNeverAddedAgain(string field, string flag)
    {
        var stone = flag.StartsWith("robinWell", StringComparison.Ordinal);
        var f = PickupMail(stone, 99, null, field, flag);
        Assert.True(f.Read().PhysicalInventoryDeltaVerified);
        Assert.Throws<InvalidDataException>(() => PickupMail(stone, 99,
            stone ? "robinWell" : "copperFound%&NL&%", field, flag).Read());
    }

    [Theory]
    [InlineData("not-enough-stone")]
    [InlineData("wrong-stone-mode")]
    [InlineData("wrong-copper-mode")]
    [InlineData("missing-letter")]
    [InlineData("missing-mailbox")]
    [InlineData("missing-tomorrow")]
    [InlineData("missing-received")]
    [InlineData("extra-letter")]
    [InlineData("duplicate")]
    [InlineData("other-player")]
    [InlineData("history")]
    [InlineData("mirror-stale")]
    [InlineData("mirror-before")]
    [InlineData("mirror-already-received")]
    [InlineData("mirror-reordered")]
    public void WateringPickupMailRejectsUnprovedEffects(string fault)
    {
        var stone = fault is "wrong-stone-mode" or "not-enough-stone";
        const string copper = "copperFound%&NL&%";
        var f = PickupMail(stone, fault == "not-enough-stone" ? 98 : 99, fault switch
        {
            "wrong-copper-mode" => "copperFound",
            "wrong-stone-mode" => "robinWell%&NL&%",
            "missing-letter" => null,
            "not-enough-stone" => "robinWell",
            _ => copper
        }, history: fault == "history");
        if (fault == "mirror-before")
            Edit(f.Stock.Before, "quests", "mail_for_tomorrow", rows => rows.AsArray().Add("extra"));
        if (fault == "mirror-stale")
            Edit(f.Stock.After, "quests", "mail_for_tomorrow", rows => rows.AsArray().RemoveAt(1));
        if (fault == "mirror-reordered")
            Put(f.Stock.After, "quests", "mail_for_tomorrow", new JsonArray("zzz", copper, "abc"));
        if (fault == "mirror-already-received")
            foreach (var frame in new[] { f.Stock.Before, f.Stock.After })
                Put(frame, "quests", "mail_received", new JsonArray("copperFound"));
        foreach (var frame in new[] { f.Stock.Before, f.Stock.After })
            Edit(frame, "world_progress", "game_state_query_unlock_state", state =>
            {
                var actor = state["players"]![0]!.AsObject();
                if (fault == "missing-mailbox") actor.Remove("mailbox");
                if (fault == "missing-tomorrow") actor.Remove("mail_for_tomorrow");
                if (fault == "missing-received") actor.Remove("mail_received");
                if (frame != f.Stock.After) return;
                if (fault == "extra-letter") actor["mail_for_tomorrow"]!.AsArray().Add("unrelated");
                if (fault == "duplicate") actor["mail_for_tomorrow"]!.AsArray().Add(copper);
                if (fault == "other-player")
                {
                    actor["mail_for_tomorrow"]!.AsArray().RemoveAt(1);
                    state["players"]![1]!["mail_for_tomorrow"]!.AsArray().Add(copper);
                }
            });
        BindMineralWatering(f);
        Assert.Throws<InvalidDataException>(() => f.Read());
    }

    private static WateringWireFixture PickupMail(bool stone, int prior, string? add,
        string? existingField = null, string? existing = null, bool history = false)
    {
        var stat = stone ? "stoneGathered" : "copperFound";
        var f = MineralWatering(stone ? "390" : "378", stat, false, 1, history ? 0 : 1, history);
        foreach (var after in new[] { false, true })
        {
            var frame = after ? f.Stock.After : f.Stock.Before;
            Edit(frame, "world_progress", "game_state_query_unlock_state", state =>
            {
                var actor = state["players"]![0]!;
                actor["stats"]![stat] = prior + (after && !history ? 1 : 0);
                foreach (var field in new[] { "mail_received", "mailbox", "mail_for_tomorrow" })
                {
                    var values = new List<string>();
                    if (field == "mail_for_tomorrow")
                    {
                        values.AddRange(["abc", "zzz"]);
                        if (after && add != null) values.Add(add);
                    }
                    if (field == existingField) values.Add(existing!);
                    actor[field] = new JsonArray(values.Order(StringComparer.Ordinal).Select(x => (JsonNode)x).ToArray());
                    Put(frame, "quests", field, new JsonArray(values.Order().Select(x => (JsonNode)x).ToArray()));
                }
                state["players"]!.AsArray().Add(new JsonObject
                {
                    ["player_id"] = "456", ["is_current"] = false, ["mail_for_tomorrow"] = new JsonArray()
                });
            });
        }
        BindMineralWatering(f);
        return f;
    }
}
