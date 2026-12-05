using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.GoalConditionedBootstrap;

namespace StardewAI.Backend.Tests;

public sealed class StorageAccessBoundaryProjectionTests
{
    private static readonly MethodInfo Normalize = typeof(CropTeacherSeedPurchaseSupport).Assembly.GetType(
        "StardewAI.GoalConditionedBootstrap.FullShipmentRecoverySettlementBoundaryProjector", true)!
        .GetMethod("NormalizePersistentEnvelope", BindingFlags.NonPublic | BindingFlags.Static)!;

    [Theory]
    [InlineData("chests", "storage_infrastructure.v1")]
    [InlineData("material_inventory_graph", "material_inventory_graph.v1")]
    public void CurrentLocationFlagIsAViewNotAResourceChange(string field, string schema)
    {
        var before = Envelope(schema);
        var after = before.DeepClone().AsObject();
        after["value"]!["access_points"]![0]!["location_is_current"] = true;
        Assert.Equal(Project(field, before), Project(field, after));
    }

    [Theory]
    [InlineData("location_id")]
    [InlineData("tile_x")]
    [InlineData("occupied_slot_count")]
    [InlineData("mutex_locked")]
    [InlineData("slots")]
    [InlineData("future_field")]
    public void ContentsPlacementLocksAndUnknownFieldsRemainPersistent(string changed)
    {
        foreach (var field in new[] { "chests", "material_inventory_graph" })
        {
            var before = Envelope(field == "chests" ? "storage_infrastructure.v1" : "material_inventory_graph.v1");
            var after = before.DeepClone().AsObject();
            after["value"]!["access_points"]![0]!["location_is_current"] = true;
            after["value"]!["access_points"]![0]![changed] = "changed";
            Assert.NotEqual(Project(field, before), Project(field, after));
        }
    }

    [Theory]
    [InlineData("chests")]
    [InlineData("material_inventory_graph")]
    public void UnknownSchemaDoesNotAcquireTheViewException(string field)
    {
        var before = Envelope("future-schema");
        var after = before.DeepClone().AsObject();
        after["value"]!["access_points"]![0]!["location_is_current"] = true;
        Assert.NotEqual(Project(field, before), Project(field, after));
    }

    private static JsonObject Envelope(string schema) => new()
    {
        ["status"] = "available",
        ["value"] = new JsonObject
        {
            ["schema_version"] = schema,
            ["inventory_nodes"] = new JsonArray(),
            ["access_points"] = new JsonArray(new JsonObject
            {
                ["location_is_current"] = false, ["location_id"] = "Farm", ["tile_x"] = 70,
                ["occupied_slot_count"] = 3, ["mutex_locked"] = false, ["slots"] = new JsonArray()
            })
        }
    };

    private static string Project(string field, JsonObject envelope) =>
        ((JsonElement)Normalize.Invoke(null, new object[] { "farm", field,
            JsonSerializer.SerializeToElement(envelope) })!).GetRawText();
}
