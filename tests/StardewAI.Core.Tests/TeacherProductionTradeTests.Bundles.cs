using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed partial class TeacherProductionTradeTests
{
    private static JsonObject Bundle(int count = 1, int quality = 0, int id = 1) =>
        JsonSerializer.SerializeToNode(new
        {
            projection_status = "exact", area_id = 0, bundle_id = id, area_complete = false, complete = false,
            completed_ingredient_count = 0, required_slot_count = 1,
            ingredients = new[] { new { ingredient_index = 0, item_id_or_category = "388",
                required_stack = count, minimum_quality = quality, completed = false } }
        })!.AsObject();

    private static TeacherProductionTradeBudget? WithBundles((SnapshotEnvelope Snapshot, StrategyCommitmentLedger Ledger) stock,
        JsonObject[] rows, string route = "undecided", string preferred = "community_center",
        int firstQuality = 0, int secondQuality = 0, int chestQuality = 0)
    {
        var (snapshot, ledger) = stock;
        var progress = JsonSerializer.SerializeToNode(snapshot.State["world_progress"])!;
        progress["community_center"] = JsonSerializer.SerializeToNode(new { status = "available", value = new
        {
            completed = false, route_state = route, max_grandpa_score_route = preferred, areas_complete = new[] { false },
            location_accessible = false, bundle_rows = rows
        } });
        snapshot.State["world_progress"] = JsonSerializer.SerializeToElement(progress);
        var farm = JsonSerializer.SerializeToNode(snapshot.State["farm"])!;
        var nodes = farm["material_inventory_graph"]!["value"]!["inventory_nodes"]!;
        var bag = nodes[0]!["slots"]!.AsArray();
        bag[0]!["quality"] = firstQuality;
        if (bag.Count > 1) bag[1]!["quality"] = secondQuality;
        nodes[1]!["slots"]![0]!["quality"] = chestQuality;
        var player = JsonSerializer.SerializeToNode(snapshot.State["player"])!;
        player["inventory"]!["value"] = bag.DeepClone();
        snapshot.State["player"] = JsonSerializer.SerializeToElement(player);
        snapshot.State["farm"] = JsonSerializer.SerializeToElement(farm);
        ledger.SourceStateHash = snapshot.StateHash = SnapshotHash.ComputeStateHash(snapshot.State);
        return TeacherProductionTradeBudget.Create(snapshot, ledger, null);
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, true)]
    public void UnopenedRequiredSlotProtectsAgainstAutomaticFirstShipmentAndBothSaleSurfaces(int count, bool spare)
    {
        var budget = WithBundles(Stock(count, true, days: 2), [Bundle()])!;
        var deposit = Trade(2, 1, true);
        var connector = Trade(2, 1, true);
        connector.Kind = "route_connector_tile";
        connector.AllowedToday = true;
        budget.Apply(Ship, [deposit, connector], [], []);
        Assert.Equal(spare, deposit.Available);
        Assert.Equal(spare, connector.Available);
        Assert.DoesNotContain(deposit.Parameters, p => p.Name == "teacher_first_shipment_only");
        var store = new EconomicCandidate { Available = true, QualifiedItemId = Wood, SlotIndex = 2, Quantity = count };
        var approach = Trade(2, count);
        budget.Apply("economy.sell_items", [approach], [store], []);
        Assert.False(store.Available);
        Assert.False(approach.Available);
        Assert.Equal(count, store.Quantity);
    }

    [Theory]
    [InlineData("choice")]
    [InlineData("done")]
    [InlineData("completed")]
    [InlineData("area_done")]
    [InlineData("post_restoration")]
    [InlineData("unknown")]
    [InlineData("category")]
    [InlineData("no_quality")]
    [InlineData("no_completed")]
    [InlineData("duplicate")]
    [InlineData("joja")]
    [InlineData("conflict")]
    [InlineData("no_route")]
    public void NeverInventAnExactMissingSlot(string reason)
    {
        var row = Bundle();
        var slot = row["ingredients"]![0]!;
        switch (reason)
        {
            case "choice":
                var extra = slot.DeepClone();
                extra["ingredient_index"] = 1;
                extra["item_id_or_category"] = "other";
                row["ingredients"]!.AsArray().Add(extra);
                break;
            case "done": slot["completed"] = true; row["completed_ingredient_count"] = 1; break;
            case "completed": row["complete"] = true; break;
            case "area_done": row["area_complete"] = true; break;
            case "post_restoration": row["area_id"] = 1; break;
            case "unknown": row["projection_status"] = "unavailable"; break;
            case "category": slot["item_id_or_category"] = "-81"; break;
            case "no_quality": slot.AsObject().Remove("minimum_quality"); break;
            case "no_completed": slot.AsObject().Remove("completed"); break;
        }
        Assert.Null(WithBundles(Stock(1, true, days: 2), reason == "duplicate" ? [row, row] : [row],
            reason switch { "joja" => "joja_locked", "conflict" => "conflicting_irreversible_flags", _ => "undecided" },
            reason == "no_route" ? "" : "community_center"));
    }

    [Theory]
    [InlineData(0, 2, true, false)]
    [InlineData(4, 0, false, true)]
    [InlineData(1, 0, true, true)]
    [InlineData(4, 2, true, false)]
    public void GoldRequirementUsesOnlyQualifyingStockOnce(int first, int second, bool sellFirst, bool sellSecond)
    {
        var budget = WithBundles(Stock(1, true, second: 1, days: 2), [Bundle(1, 2)],
            firstQuality: first, secondQuality: second)!;
        var a = Trade(2, 1);
        var b = Trade(3, 1);
        budget.Apply(Ship, [a, b], [], []);
        Assert.Equal(sellFirst, a.Available);
        Assert.Equal(sellSecond, b.Available);
    }

    [Theory]
    [InlineData(false, 2, 0, true, false)]
    [InlineData(false, 2, 1, false, false)]
    [InlineData(true, 2, 0, false, false)]
    [InlineData(false, 0, 0, false, true)]
    public void ConstrainedUsesGoFirstAndCannotSpendChestStockTwice(bool locked, int quality, int reserved,
        bool goldSpare, bool normalSpare)
    {
        var budget = WithBundles(Stock(1, locked, second: 1, days: 2, reserved: reserved),
            [Bundle(1), Bundle(5, 2, 2)], firstQuality: 2, chestQuality: quality)!;
        var gold = Trade(2, 1);
        var normal = Trade(3, 1);
        budget.Apply(Ship, [gold, normal], [], []);
        Assert.Equal(goldSpare, gold.Available);
        Assert.Equal(normalSpare, normal.Available);
    }

    [Theory]
    [InlineData(2, false)]
    [InlineData(3, true)]
    public void OnlyUnclaimedBagStockCountsForTheBundle(int count, bool spare)
    {
        var stock = Stock(count, true, days: 2, reserved: 1);
        var claim = Assert.Single(stock.Ledger.MaterialReservations);
        claim.NodeId = "player:1";
        claim.SlotIndex = 2;
        var budget = WithBundles(stock, [Bundle()])!;
        var unit = Trade(2, 1, true);
        budget.Apply(Ship, [unit], [], []);
        Assert.Equal(spare, unit.Available);
    }

    [Theory]
    [InlineData("economy.ship_items")]
    [InlineData("economy.sell_items")]
    public void StaleOrRedirectedTradeCannotReuseTheSurplusBinding(string option)
    {
        var stock = Stock(2, false, days: 2);
        var budget = WithBundles(stock, [Bundle()])!;
        var route = Trade(2, option == Ship ? 1 : 2);
        budget.Apply(option, [route], [], []);
        Assert.True(route.Available);
        Assert.Contains(route.Parameters, p => p.Name == TeacherBundleTrade.Marker);
        var row = new StardewAI.Contracts.Training.PolicyEventCandidatePrediction
        {
            OptionId = option, SlotIndex = 2, QualifiedItemId = Wood, Quantity = route.Quantity, Parameters = route.Parameters
        };
        bool Bound() => TeacherBundleTrade.Matches(row, stock.Snapshot.StateHash, stock.Ledger);
        Assert.True(Bound());
        row.SlotIndex = 3;
        Assert.False(Bound());
        row.SlotIndex = 2;
        Assert.False(TeacherBundleTrade.Matches(row, "new", stock.Ledger));
        stock.Ledger.Revision++;
        Assert.False(Bound());
    }

    [Theory]
    [InlineData(451, false)]
    [InlineData(452, true)]
    public void BundleAndConstructionCannotPromiseTheSameUnit(int count, bool spare)
    {
        var budget = WithBundles(Stock(count, true), [Bundle()])!;
        var unit = Trade(2, 1);
        budget.Apply(Ship, [unit], [], []);
        Assert.Equal(spare, unit.Available);
    }

    [Theory]
    [InlineData(50, 10, false, 0, false, false)]
    [InlineData(51, 10, false, 0, true, false)]
    [InlineData(51, 10, false, 1, false, false)]
    [InlineData(60, 1, false, 0, false, true)]
    [InlineData(61, 1, false, 0, true, true)]
    [InlineData(499, 11, true, 0, false, false)]
    [InlineData(499, 12, true, 0, true, true)]
    [InlineData(450, 61, true, 0, true, true)]
    public void SharedChoiceUnitsCannotAlsoFundConstructionOrAnotherClaim(
        int large, int small, bool construction, int held, bool firstFree, bool secondFree)
    {
        var stock = Stock(large, true, second: small, days: construction ? -1 : 2, reserved: held);
        if (held > 0)
        {
            var claim = Assert.Single(stock.Ledger.MaterialReservations);
            claim.NodeId = "player:1";
            claim.SlotIndex = 2;
        }
        JsonObject Choice(int id, int count)
        {
            var row = Bundle(count, id: id);
            row["note_appears"] = true;
            row["ingredients"]!.AsArray().Add(new JsonObject
            {
                ["ingredient_index"] = 1, ["item_id_or_category"] = "390",
                ["completed"] = false, ["required_stack"] = 1, ["minimum_quality"] = 0
            });
            row["donation_candidates"] = JsonSerializer.SerializeToNode(new[] { large, small }
                .Select((stack, i) => new
                {
                    inventory_slot_index = 2 + i, ingredient_index = 0, qualified_item_id = Wood, quality = i,
                    stack_before = stack, stack_after = stack - count, required_stack = count,
                    inventory_item_total_before = large + small, inventory_item_total_after = large + small - count,
                    completed_ingredient_count_before = 0, completed_ingredient_count_after = 2, completes_bundle = true,
                    expected_bundle_reward_available_after = true, expected_complete_bundle_count_after = 1,
                    completes_area = false, expected_area_complete_after = false,
                    expected_area_completion_mail_pending_after = false, expected_bulletin_thank_you_pending_after = false,
                    action_status = "community_center_not_current_location"
                }).Where(o => o.stack_before >= count));
            return row;
        }
        WithBundles(stock, [Choice(1, 10), Choice(2, 50)], secondQuality: 1);
        var (s, ledger) = stock;
        var world = JsonSerializer.SerializeToNode(s.State["world_progress"])!;
        var center = world["community_center"]!["value"]!;
        center["can_read_junimo_text"] = true;
        center["bundle_data_row_count"] = 2;
        center["projected_bundle_row_count"] = 2;
        center["unavailable_bundle_row_count"] = 0;
        s.State["world_progress"] = JsonSerializer.SerializeToElement(world);
        ledger.SourceStateHash = s.StateHash = SnapshotHash.ComputeStateHash(s.State);
        var budget = TeacherProductionTradeBudget.Create(s, ledger, null)!;
        var first = Trade(2, 1);
        var second = Trade(3, 1);
        budget.Apply(Ship, [first, second], [], []);
        Assert.Equal(firstFree, first.Available);
        Assert.Equal(secondFree, second.Available);
        if (!construction)
        {
            Assert.Equal(firstFree, budget.GiftSurplus(Wood, 2, large, 0));
            var sale = Trade(2, large);
            budget.Apply("economy.sell_items", [sale], [], []);
            Assert.False(sale.Available);
        }
        else if (firstFree && secondFree)
            Assert.False(budget.Choices.Allows(3, 1, i => i == 2 ? 1 : 0, ordinaryTrade: true));
    }

    [Theory]
    [InlineData(5, 2, 0, "exact", false)]
    [InlineData(6, 2, 0, "exact", true)]
    [InlineData(6, 4, 1, "exact", false)]
    [InlineData(5, 1, 0, "low_grade", true)]
    [InlineData(5, 2, 0, "unknown", true)]
    [InlineData(5, 2, 0, "inaccessible", true)]
    [InlineData(5, 2, 0, "complete", true)]
    [InlineData(5, 2, 0, "joja", true)]
    [InlineData(5, 2, 0, "delivered_column", true)]
    [InlineData(10, 2, 0, "two_bundles", false)]
    [InlineData(11, 2, 0, "two_bundles", true)]
    [InlineData(6, 2, 0, "mandatory", false)]
    [InlineData(7, 2, 0, "mandatory", true)]
    [InlineData(455, 2, 0, "production", false)]
    [InlineData(456, 2, 0, "production", true)]
    public void OnlyAnAchievableSetProtectsTheActualSpare(int count, int quality, int reserved, string mode, bool spare)
    {
        var stock = Stock(count, true, days: mode == "production" ? -1 : 2, reserved: reserved);
        if (reserved > 0)
        {
            var claim = Assert.Single(stock.Ledger.MaterialReservations);
            claim.NodeId = "player:1";
            claim.SlotIndex = 2;
        }
        var row = Bundle(5, 2);
        var other = row["ingredients"]![0]!.DeepClone();
        other["ingredient_index"] = 1;
        other["item_id_or_category"] = "390";
        row["ingredients"]!.AsArray().Add(other);
        row["note_appears"] = mode != "inaccessible";
        row["complete"] = mode == "complete";
        if (mode == "delivered_column")
        {
            row["ingredients"]![0]!["completed"] = true;
            row["completed_ingredient_count"] = 1;
            row["donation_candidates"] = new JsonArray();
        }
        else if (mode != "unknown")
            row["donation_candidates"] = JsonSerializer.SerializeToNode(new[] { new
            {
                inventory_slot_index = 2, ingredient_index = 0, qualified_item_id = Wood, quality,
                stack_before = count, stack_after = count - 5, required_stack = 5,
                inventory_item_total_before = count, inventory_item_total_after = count - 5,
                completed_ingredient_count_before = 0, completed_ingredient_count_after = 2, completes_bundle = true,
                expected_bundle_reward_available_after = true, expected_complete_bundle_count_after = 1,
                completes_area = false, expected_area_complete_after = false,
                expected_area_completion_mail_pending_after = false, expected_bulletin_thank_you_pending_after = false,
                action_status = "community_center_not_current_location"
            } });
        var rows = new List<JsonObject> { row };
        if (mode == "mandatory") rows.Add(Bundle(id: 2));
        if (mode == "two_bundles")
        {
            var copy = row.DeepClone().AsObject();
            copy["bundle_id"] = 2;
            rows.Add(copy);
        }
        WithBundles(stock, rows.ToArray(), mode == "joja" ? "joja_locked" : "undecided", firstQuality: quality);
        var world = JsonSerializer.SerializeToNode(stock.Snapshot.State["world_progress"])!;
        var center = world["community_center"]!["value"]!;
        center["community_center_is_current_location"] = false;
        center["can_read_junimo_text"] = true;
        center["bundle_data_row_count"] = rows.Count;
        center["projected_bundle_row_count"] = rows.Count;
        center["unavailable_bundle_row_count"] = 0;
        stock.Snapshot.State["world_progress"] = JsonSerializer.SerializeToElement(world);
        stock.Ledger.SourceStateHash = stock.Snapshot.StateHash = SnapshotHash.ComputeStateHash(stock.Snapshot.State);
        var gaps = new Dictionary<string, long>();
        var budget = TeacherProductionTradeBudget.Create(stock.Snapshot, stock.Ledger, null, shortfalls: gaps);
        var departure = Trade(2, 1);
        departure.Kind = "route_connector_tile";
        budget?.Apply(Ship, [departure], [], []);
        Assert.Equal(spare, departure.Available);
        Assert.Empty(gaps);
    }
}
