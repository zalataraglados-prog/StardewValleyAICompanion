using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using StardewAI.Contracts.Training;
using StardewAI.GoalConditionedBootstrap;

namespace StardewAI.Backend.Tests;

public sealed partial class NativePickupInventoryBoundaryTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ConnectorCollectionAccountsForEachOriginalChunk(bool newSlot)
    {
        var f = ConnectorStock(newSlot);
        var proof = NativeOutputObservationBoundary.ReadConnectorPickups(f.Request, ConnectorResult(f), f.Before, f.After);
        Assert.Equal(6, proof.Inventory.Evidence.ObservedPickupUnits);
        Assert.False(proof.ResourceCreditAuthorized);
        Assert.Throws<InvalidDataException>(() => Resources(f));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ConnectorCollectionVerifiesNonCropSeedEcho(bool newSlot)
    {
        var f = ConnectorStock(newSlot);
        // Reclassify the fixture object without depending on any particular seed ID.
        foreach (var snapshot in new[] { f.Before, f.After })
        {
            if (newSlot && snapshot == f.Before) continue;
            Edit(snapshot, "player", "inventory", rows => rows[0]!["category"] = -74);
            var row = snapshot.State["player"].GetProperty("inventory").GetProperty("value")[0];
            var seed = new JsonObject { ["seed_id"] = row.GetProperty("item_id").GetString(), ["crop_catalog_match"] = false };
            foreach (var key in new[] { "slot_index", "item_id", "qualified_item_id", "display_name", "quality", "category", "stack" })
                seed[key] = JsonNode.Parse(row.GetProperty(key).GetRawText());
            Put(snapshot, "player", "seed_inventory", new JsonArray(seed));
        }
        void Verify()
        {
            Rebind(f);
            f.Receipt.ConnectorArrivalStateHash = f.After.StateHash;
            NativeOutputObservationBoundary.ReadConnectorPickups(f.Request, ConnectorResult(f), f.Before, f.After);
        }
        Verify();
        Edit(f.After, "player", "seed_inventory", rows => rows[0]!["crop_catalog_match"] = true);
        Assert.Throws<InvalidDataException>(Verify);
        Put(f.After, "player", "seed_inventory", new JsonArray());
        Assert.Throws<InvalidDataException>(Verify);
    }

    [Theory]
    [InlineData("source")]
    [InlineData("wrong-location")]
    [InlineData("wrong-origin-map")]
    [InlineData("selection")]
    [InlineData("actor")]
    [InlineData("day")]
    [InlineData("unowned")]
    [InlineData("paid")]
    [InlineData("before")]
    [InlineData("arrival")]
    [InlineData("callback-time")]
    [InlineData("queue-item")]
    [InlineData("nonce")]
    [InlineData("tool")]
    [InlineData("missing-observation")]
    [InlineData("missing-cut")]
    [InlineData("duplicate")]
    [InlineData("lost-chunk")]
    [InlineData("foreign-group")]
    [InlineData("wrong-quality")]
    [InlineData("wrong-item")]
    [InlineData("collection-failed")]
    [InlineData("admission-failed")]
    [InlineData("slot")]
    [InlineData("funds")]
    [InlineData("foreign-stock")]
    [InlineData("access")]
    [InlineData("unrelated")]
    public void ConnectorCollectionRejectsUnboundOrUnexplainedChanges(string fault)
    {
        var f = ConnectorStock();
        var r = f.Receipt;
        var call = r.Collections[0];
        switch (fault)
        {
            case "source": r.LocationId = "Other"; break;
            case "wrong-location": f.Request.ExpectedTargetLocation = "Other"; break;
            case "wrong-origin-map": Edit(f.Before, "current_location", "identity", row => row["name_or_unique_name"] = "Other"); break;
            case "selection": Put(f.After, "player", "current_tool_index", JsonValue.Create(0)!); break;
            case "actor": r.InventoryPayloadAfter!.ActorId = "456"; break;
            case "day": Put(f.After, "time", "total_days", JsonValue.Create(2)!); break;
            case "unowned": f.Request.ActionOriginConnectorPickups = false; break;
            case "paid": f.Request.ConnectorKind = "bus"; break;
            case "before": Edit(f.Before, "current_location", "debris", rows => rows[0]!["chunk_count"] = 8); break;
            case "callback-time": call.AfterGameTick++; break;
            case "queue-item": r.QueueItemId += "-other"; break;
            case "nonce": r.RequestNonce += "1"; break;
            case "tool": f.Request.ActionOriginWateringResources = true; break;
            case "missing-cut": r.ConnectorOriginRemainingGroups = null; break;
            case "duplicate": r.Collections[1].ChunkId = call.ChunkId; break;
            case "lost-chunk": r.AfterDebris = []; r.ConnectorOriginRemainingGroups = 0; break;
            case "foreign-group": r.AfterDebris[0].DebrisId = Guid.NewGuid().ToString("N"); break;
            case "wrong-quality": call.DebrisBefore!.ItemQuality++; break;
            case "wrong-item": call.DebrisBefore!.RawItemId = "(O)92"; break;
            case "collection-failed": call.NativeReturn = false; break;
            case "admission-failed": call.InventoryAdmissions[0].NativeReturn = false; break;
            case "slot": r.InventoryPayloadAfter!.Slots![0].ItemReferenceId = Guid.NewGuid().ToString("N"); break;
            case "funds": Put(f.After, "player", "money", JsonValue.Create(501)!); break;
            case "foreign-stock": Edit(f.After, "farm", "material_inventory_graph", graph =>
                graph["inventory_nodes"]![1]!["slots"]![0]!["stack"] = 8); break;
            case "access": Edit(f.After, "farm", "material_inventory_graph", graph =>
                graph["access_points"]![0]!["location_is_current"] = true); break;
            case "unrelated": Put(f.After, "farm", "future_persistent", JsonValue.Create("changed")!); break;
            case "missing-observation": case "arrival": break;
            default: throw new ArgumentOutOfRangeException(nameof(fault));
        }
        Rebind(f);
        r.ConnectorArrivalStateHash = fault == "arrival" ? f.Before.StateHash : f.After.StateHash;
        var result = ConnectorResult(f);
        if (fault == "missing-observation") result.ActionOriginObservation = null;
        Assert.Throws<InvalidDataException>(() =>
            NativeOutputObservationBoundary.ReadConnectorPickups(f.Request, result, f.Before, f.After));
    }

    [Theory]
    [InlineData("expired", true)]
    [InlineData("still-present", true)]
    [InlineData("collectible-kind", false)]
    [InlineData("essential", false)]
    [InlineData("item", false)]
    [InlineData("missing-id-field", false)]
    [InlineData("changed-origin", false)]
    [InlineData("claimed-as-item", false)]
    [InlineData("lost-resource", false)]
    [InlineData("foreign-tail", false)]
    public void ConnectorKeepsTransientChunksSeparateFromCollectedGoods(string scenario, bool valid)
    {
        var f = ConnectorStock();
        var receipt = f.Receipt;
        var effect = new ActionOriginObservedDebris
        {
            DebrisId = Guid.NewGuid().ToString("N"), RuntimeType = "StardewValley.Debris",
            DebrisType = "CHUNKS", ChunkType = scenario == "collectible-kind" ? 8 : 12,
            ChunkIds = [Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N")]
        };
        receipt.BeforeDebris = [.. receipt.BeforeDebris, effect];
        var source = new JsonObject
        {
            ["debris_index"] = 1, ["debris_type"] = effect.DebrisType, ["chunk_type"] = effect.ChunkType,
            ["item_id"] = null, ["qualified_item_id"] = null, ["item_quality"] = 0,
            ["item"] = null, ["is_essential_item"] = false, ["chunk_count"] = effect.ChunkIds.Length
        };
        switch (scenario)
        {
            case "essential": source["is_essential_item"] = true; break;
            case "item": source["item"] = new JsonObject { ["stack"] = 1 }; break;
            case "missing-id-field": source.Remove("qualified_item_id"); break;
            case "changed-origin": source["chunk_type"] = 8; break;
            case "claimed-as-item":
                var call = receipt.Collections[0];
                call.DebrisId = effect.DebrisId;
                call.DebrisBefore = CloneWatering(effect);
                call.ChunkId = effect.ChunkIds[0];
                break;
            case "lost-resource": receipt.AfterDebris = []; break;
            case "still-present":
            case "foreign-tail":
                var end = CloneWatering(effect);
                if (scenario == "foreign-tail") end.ChunkIds[0] = Guid.NewGuid().ToString("N");
                receipt.AfterDebris = [.. receipt.AfterDebris, end];
                break;
        }
        receipt.ConnectorOriginRemainingGroups = receipt.AfterDebris.Length;
        Edit(f.Before, "current_location", "debris", rows => rows.AsArray().Add(source));
        Rebind(f);
        receipt.ConnectorArrivalStateHash = f.After.StateHash;
        NativePickupResourceSummary Read() => NativeOutputObservationBoundary.ReadConnectorPickups(
            f.Request, ConnectorResult(f), f.Before, f.After);
        if (!valid)
        {
            Assert.Throws<InvalidDataException>(() => Read());
            return;
        }
        var proof = Read();
        Assert.Equal(6, proof.Inventory.Evidence.ObservedPickupUnits);
        Assert.False(proof.ResourceCreditAuthorized);
    }

    private static TrainingExecutionResult ConnectorResult(PickupFixture f) => new()
    {
        RunId = f.Request.RunId, QueueId = f.Request.QueueId, QueueItemId = f.Request.QueueItemId,
        BeforeStateHash = f.Before.StateHash, OptionId = f.Request.OptionId, Status = "applied",
        PrimitiveKind = "traverse_connector", PrimitiveVerificationStatus = "verified",
        ProductAfterStateHash = f.After.StateHash, ProductAfterGameTick = f.After.GameTick, ActionOriginObservation = f.Receipt
    };

    private static PickupFixture ConnectorStock(bool newSlot = false)
    {
        var f = ResourceFixture(newSlot);
        f.Request.OptionId = f.Request.SourcePlanningOptionId = "executor.traverse_connector";
        f.Request.LocationId = "Farm";
        f.Request.ExpectedTargetLocation = "BusStop";
        f.Request.ConnectorKind = "warp";
        f.Request.ActionOriginConnectorPickups = true;
        f.Receipt.ConnectorOriginRemainingGroups = 1;
        foreach (var snapshot in new[] { f.Before, f.After })
        {
            Put(snapshot, "farm", "crop_catalog", new JsonArray());
            Put(snapshot, "current_location", "identity", new JsonObject { ["name_or_unique_name"] = snapshot == f.Before ? "Farm" : "BusStop" });
            Put(snapshot, "player", "current_tool_index", JsonValue.Create(1)!);
            Put(snapshot, "player", "seed_inventory", new JsonArray());
            Edit(snapshot, "farm", "material_inventory_graph", graph =>
            {
                graph["inventory_nodes"]![0]!["location_id"] = snapshot == f.Before ? "Farm" : "BusStop";
                graph["access_points"]![0]!["location_id"] = "Farm";
                graph["access_points"]![0]!["location_is_current"] = snapshot == f.Before;
            });
            Edit(snapshot, "player", "inventory", rows => rows[0]!["category"] = -16);
        }
        f.Receipt.InventoryPayloadAfter!.LocationId = "BusStop";
        Put(f.After, "player", "location_id", JsonValue.Create("BusStop")!);
        var group = f.Receipt.BeforeDebris[0];
        group.RawItemId = "(O)388";
        group.DebrisType = "RESOURCE";
        group.ChunkIds = Enumerable.Range(0, 7).Select(_ => Guid.NewGuid().ToString("N")).ToArray();
        var incoming = f.Receipt.Collections[0].InventoryAdmissions[0];
        var xml = XElement.Parse(incoming.Item!.SerializedStateXml);
        xml.Element("stack")!.Value = "1";
        SetXml(incoming.Item, xml);
        var first = incoming.InventoryBefore;
        var template = f.Receipt.Collections[0];
        f.Receipt.Collections = Enumerable.Range(0, 6).Select(i =>
        {
            var row = CloneWatering(template);
            row.Ordinal = i + 1;
            row.ChunkId = group.ChunkIds[i];
            row.DebrisBefore!.ChunkIds = group.ChunkIds[i..];
            var admission = row.InventoryAdmissions.Single();
            admission.OfferedQuantity = 1;
            admission.InventoryBefore = first + i;
            admission.InventoryAfter = first + i + 1;
            return row;
        }).ToArray();
        var tail = CloneWatering(group);
        tail.ChunkIds = group.ChunkIds[6..];
        f.Receipt.AfterDebris = [tail];
        Put(f.Before, "current_location", "debris", JsonSerializer.SerializeToNode(new[] { new {
            debris_index = 0, debris_type = group.DebrisType, chunk_type = group.ChunkType, qualified_item_id = group.RawItemId,
            item_id = group.RawItemId, item_quality = group.ItemQuality, chunk_count = 7, pickup_executor_status = "covered_by_current_location_debris_pickup"
        } })!);
        Rebind(f);
        f.Receipt.ConnectorArrivalStateHash = f.After.StateHash;
        return f;
    }
}
