using System.Text.Json.Nodes;
using System.Xml.Linq;
using StardewAI.GoalConditionedBootstrap;

namespace StardewAI.Backend.Tests;

public sealed partial class NativePickupInventoryBoundaryTests
{
    [Theory]
    [InlineData("390", "stoneGathered", false, 1, 1)]
    [InlineData("390", "stoneGathered", true, 6, 1)]
    [InlineData("380", "ironFound", false, 6, 6)]
    [InlineData("378", "copperFound", true, 6, 6)]
    [InlineData("384", "goldFound", false, 6, 6)]
    [InlineData("386", "iridiumFound", true, 6, 6)]
    public void WateringCountersFollowNativeReceivesNotEndStacks(string id, string stat, bool newSlot, int amount, int increase)
    {
        var f = MineralWatering(id, stat, newSlot, amount, increase);
        var raw = f.Raw();
        var summary = f.Read();
        Assert.Equal(amount, summary.Inventory.Evidence.ObservedPickupUnits);
        Assert.True(summary.UnrelatedPersistentStateVerified);
        Assert.False(summary.ResourceCreditAuthorized);
        Assert.False(summary.FormalProductTrainingAuthorized);
        Assert.Equal(raw, f.Raw());
        Assert.Throws<InvalidDataException>(() => ResourceBoundaryInvoke("VerifyWatering",
            f.Stock.Before, f.Stock.After, "Farm", new MoneyRevenueCropPlantingTile(71, 16), true));
    }

    [Theory]
    [InlineData("units")]
    [InlineData("missing")]
    [InlineData("different-stat")]
    [InlineData("wrong-player")]
    [InlineData("extra-mail")]
    [InlineData("extra-stat")]
    [InlineData("history")]
    [InlineData("other-slot")]
    [InlineData("missing-baseline")]
    [InlineData("ambiguous-current")]
    public void WateringCountersRejectUnwitnessedOrUnrelatedChanges(string fault)
    {
        var f = MineralWatering("390", "stoneGathered", false, 6, 1, received: fault == "history");
        if (fault == "missing-baseline")
            Edit(f.Stock.Before, "world_progress", "game_state_query_unlock_state", state => state["players"]![0]!["stats"] = null);
        if (fault == "ambiguous-current")
            foreach (var frame in new[] { f.Stock.Before, f.Stock.After })
                Edit(frame, "world_progress", "game_state_query_unlock_state", state =>
                    state["players"]!.AsArray().Add(new JsonObject { ["player_id"] = "456", ["is_current"] = true }));
        Edit(f.Stock.After, "world_progress", "game_state_query_unlock_state", state =>
        {
            var actor = state["players"]![0]!;
            var stats = actor["stats"]!;
            switch (fault)
            {
                case "units": stats["stoneGathered"] = 7; break;
                case "missing": stats["stoneGathered"] = 1; break;
                case "different-stat": stats["stoneGathered"] = 1; stats["ironFound"] = 6; break;
                case "wrong-player": actor["player_id"] = "456"; break;
                case "extra-mail": actor["mail_for_tomorrow"] = new JsonArray("unexpected"); break;
                case "extra-stat": stats["dirtHoed"] = 1; break;
            }
        });
        if (fault == "other-slot")
            Edit(f.Stock.After, "player", "inventory", rows => rows[1]!["qualified_item_id"] = "(T)CopperWateringCan");
        BindMineralWatering(f);
        Assert.Throws<InvalidDataException>(() => f.Read());
    }

    [Fact]
    public void WateringCountersDoNotCountAlreadyReceivedDebrisAgain()
        => Assert.True(MineralWatering("390", "stoneGathered", false, 1, 0, received: true).Read().PhysicalInventoryDeltaVerified);

    [Theory]
    [InlineData(2, true)]
    [InlineData(1, false)]
    public void WateringCountersKeepDistinctReceivesIntoOneResidentStack(int increase, bool allowed)
    {
        var f = MineralWatering("390", "stoneGathered", false, 6, increase);
        var collection = f.Receipt.Collections.Single();
        var original = collection.InventoryAdmissions.Single();
        collection.InventoryAdmissions = new[] { 1, 4 }.Select(before =>
        {
            var part = CloneWatering(original);
            part.InventoryBefore = before;
            part.InventoryAfter = before + 3;
            part.OfferedQuantity = 3;
            var xml = XElement.Parse(part.Item!.SerializedStateXml);
            xml.Element("stack")!.Value = "3";
            SetXml(part.Item, xml);
            return part;
        }).ToArray();
        if (allowed) Assert.Single(f.Read().Inventory.Slots);
        else Assert.Throws<InvalidDataException>(() => f.Read());
    }

    private static void BindMineralWatering(WateringWireFixture f)
    {
        Rebind(f.Stock);
        f.Receipt.BeforeStateHash = f.Result.BeforeStateHash = f.Stock.Before.StateHash;
        f.Result.ProductAfterStateHash = f.Stock.After.StateHash;
    }

    private static WateringWireFixture MineralWatering(string id, string stat, bool newSlot, int amount, int increase, bool received = false)
    {
        var f = WateringMetadataFixture(newSlot);
        var qualified = "(O)" + id;
        var admission = f.Receipt.Collections.Single().InventoryAdmissions.Single();
        var debris = f.Receipt.Collections.Single().DebrisBefore!;
        debris.RawItemId = debris.RawState!.Identity!.ItemId!.Value = qualified;
        var prior = newSlot ? 0 : 1;
        admission.OfferedQuantity = amount;
        admission.InventoryBefore = prior;
        admission.InventoryAfter = prior + amount;
        admission.Item!.QualifiedItemId = qualified;
        SetXml(admission.Item, ItemXml(admission.Item.SerializedStateXml, amount, received));

        foreach (var after in new[] { false, true })
        {
            var snapshot = after ? f.Stock.After : f.Stock.Before;
            var payload = after ? f.Receipt.InventoryPayloadAfter! : f.Receipt.InventoryPayloadBefore!;
            var total = (after ? f.Receipt.InventoryAfter : f.Receipt.InventoryBefore).Single(row => row.QualifiedItemId == "(O)388");
            var count = after ? prior + amount : prior;
            total.QualifiedItemId = qualified;
            total.Quantity = count;
            var slot = payload.Slots![0];
            if (count > 0)
            {
                slot.QualifiedItemId = qualified;
                slot.Stack = count;
                SetXml(slot, ItemXml(slot.SerializedStateXml!, count, true));
                var node = payload.GraphState!.Nodes!.Single(row => row.ReferenceId == slot.ItemReferenceId);
                node.QualifiedItemId = qualified;
                node.Stack = count;
                Edit(snapshot, "player", "inventory", rows => SetItem(rows[0]!));
            }
            Edit(snapshot, "farm", "material_inventory_graph", graph =>
            {
                var nodes = graph["inventory_nodes"]!;
                if (count > 0) SetItem(nodes[0]!["slots"]![0]!);
                nodes[1]!["slots"]![0]!["qualified_item_id"] = qualified;
                var quantity = graph["quantity_rows"]!.AsArray().Single(row => row!["qualified_item_id"]!.GetValue<string>() == "(O)388")!;
                quantity["qualified_item_id"] = qualified;
                quantity["available_quantity"] = count;
            });
            Edit(snapshot, "world_progress", "marriage_house", house => house["house_upgrade"]!["inventory_item_count"] = 0);
            var stats = new JsonObject { ["stepsTaken"] = after ? 119 : 118 };
            if (!newSlot || after) stats[stat] = prior + (after ? increase : 0);
            Put(snapshot, "world_progress", "game_state_query_unlock_state", new JsonObject
            {
                ["current_player_id"] = "123",
                ["players"] = new JsonArray(new JsonObject { ["player_id"] = "123", ["is_current"] = true, ["stats"] = stats })
            });

            void SetItem(JsonNode row)
            {
                row["qualified_item_id"] = qualified;
                row["item_id"] = id;
                row["display_name"] = id;
                row["context_tags"] = new JsonArray("id_o_" + id);
                row["stack"] = count;
            }
        }
        BindMineralWatering(f);
        return f;

        XElement ItemXml(string source, int stack, bool history)
        {
            var xml = XElement.Parse(source);
            xml.Element("itemId")!.Value = id;
            xml.Element("name")!.Value = id;
            xml.Element("stack")!.Value = stack.ToString();
            xml.Element("hasBeenInInventory")!.Value = history ? "true" : "false";
            return xml;
        }
    }
}
