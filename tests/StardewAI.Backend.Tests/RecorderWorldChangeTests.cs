using System.Security.Cryptography;
using System.Text.Json;
using StardewAI.DemonstrationRecorder;
using Stack = StardewAI.DemonstrationRecorder.WorldChangeFacts.Stack;
using ChestMenu = StardewAI.DemonstrationRecorder.WorldChangeFacts.ChestMenu;

namespace StardewAI.Backend.Tests;

public sealed class RecorderWorldChangeTests
{
    [Fact]
    public void FirstOpenAndReopenCaptureIndependentValuesAtPhysicalSlots()
    {
        var chest = new object();
        Stack?[] items = [new("(O)388", 0, 17), null, new("(O)330", 0, 4), new("(O)330", 2, 1)];
        var menu = new ChestMenu(chest, chest, items);
        var first = WorldChangeFacts.OpeningSlots<Stack>(menu, default, chest, items, s => s);
        Array.Clear(items);
        var reopened = WorldChangeFacts.OpeningSlots<Stack>(menu, default, chest, items, s => s);

        Assert.NotNull(first);
        Assert.Equal(new WorldChangeFacts.OpeningSlot[] {
            new(0, "(O)388", 0, 17), new(2, "(O)330", 0, 4), new(3, "(O)330", 2, 1)
        }, first);
        Assert.NotNull(reopened);
        Assert.Empty(reopened);
    }

    [Fact]
    public void ReplacingTheMenuOnTransferDoesNotEvenEnumerateTheChest()
    {
        var chest = new object();
        var items = Enumerable.Repeat(1, 1).Select<int, Stack>(_ => throw new InvalidOperationException("Unexpected scan"));
        var menu = new ChestMenu(chest, chest, items);
        foreach (var previous in new ChestMenu[] {
            menu, new(chest, null, null), new(null, chest, null), new(null, null, items)
        })
            Assert.Null(WorldChangeFacts.OpeningSlots<Stack>(menu, previous, chest, items, s => s));
    }

    [Fact]
    public void DirectSwitchToAnotherChestUsesReferenceIdentityNotEqualContents()
    {
        var first = new Stack("(BC)130", 0, 1);
        var next = first with { };
        Stack[] items = [new("(O)388", 0, 17)];
        var previous = new ChestMenu(first, first, items.ToArray());
        foreach (var current in new ChestMenu[] {
            new(next, next, items), new(next, null, items), new(null, next, items)
        })
        {
            var opened = WorldChangeFacts.OpeningSlots<Stack>(current, previous, next, items, s => s);
            Assert.NotNull(opened);
            Assert.Equal(17, Assert.Single(opened).stack);
        }
    }

    [Fact]
    public void MissingOrConflictingMenuAndInventoryReferencesAreNotOpeningEvidence()
    {
        var chest = new object();
        var other = new object();
        Stack[] items = [new("(O)330", 0, 4)];
        foreach (var current in new ChestMenu[] {
            new(null, null, items), new(other, chest, items), new(chest, other, items),
            new(chest, chest, null), new(chest, chest, items.ToArray())
        })
            Assert.Null(WorldChangeFacts.OpeningSlots<Stack>(current, default, chest, items, s => s));
    }

    [Fact]
    public void RemovalAndZeroSizeAreOneObservationButEqualItemsStaySeparate()
    {
        var first = new Stack("(O)330", 0, 0);
        var second = first with { };
        var observed = WorldChangeFacts.Chest<Stack>([], [first, second], [(first, 1, 0)], [], s => s);
        Assert.Equal(2, observed.Changes.Length);
        var known = Assert.Single(observed.Changes.Where(c => c.old_size.HasValue));
        Assert.True(known.removed);
        Assert.Equal(1, known.old_size);
        Assert.Equal(0, known.new_size);
        var unknown = Assert.Single(observed.Changes.Where(c => !c.old_size.HasValue));
        Assert.True(unknown.removed);
        Assert.Null(unknown.new_size);
        Assert.Null(unknown.slot_index_after);
        Assert.Equal(0, Assert.Single(observed.After).quantity);
    }

    [Fact]
    public void OnlyAffectedKindsAndQualitiesAreCountedAtTheirActualSlots()
    {
        var moved = new Stack("(O)399", 0, 4);
        var increased = moved with { };
        var high = moved with { quality = 4 };
        var output = WorldChangeFacts.Chest<Stack>([moved, high], [], [(increased, 2, 4)],
            [null, increased, new("(O)388", 0, 54), moved, high, high with { stack = 1 }, moved with { quality = 1 }], s => s);
        Assert.Equal(3, output.Changes.Length);
        Assert.Equal(3, Assert.Single(output.Changes.Where(c => c.added && c.item.quality == 0)).slot_index_after);
        Assert.Equal(1, Assert.Single(output.Changes.Where(c => !c.added)).slot_index_after);
        Assert.Equal(2, output.After.Length);
        var ordinary = Assert.Single(output.After.Where(row => row.quality == 0));
        Assert.Equal(8, ordinary.quantity);
        Assert.Equal(new[] { 1, 3 }, ordinary.slots.Select(s => s.slot_index));
        Assert.Equal(5, Assert.Single(output.After.Where(row => row.quality == 4)).quantity);
    }

    [Theory]
    [InlineData(true, null, "placed", "chest:Farm%3Aa%25:2,8")]
    [InlineData(false, null, "unknown", null)]
    [InlineData(true, "team:store", "shared", "global:team%3Astore")]
    [InlineData(false, "team:store", "shared", "global:team%3Astore")]
    public void StorageIdentityIsNotInferredFromLocationAlone(bool verified, string? id, string kind, string? node)
    {
        Assert.Equal((kind, node), WorldChangeFacts.Storage("Farm:a%", 2, 8, verified, id));
    }

    [Theory]
    [InlineData(9, false, true, 3, 9)]
    [InlineData(9, true, true, 0, 9)]
    [InlineData(null, false, true, 3, 3)]
    [InlineData(null, false, true, 0, null)]
    [InlineData(null, false, false, 3, null)]
    [InlineData(null, true, true, 1, null)]
    [InlineData(0, true, true, 1, null)]
    public void MissingRemovedStackIsNotAPickup(int? stack, bool removed, bool units, int chunks, int? expected)
    {
        Assert.Equal(expected, WorldChangeFacts.GroundQuantity(stack, removed, units, chunks));
    }

    [Fact]
    public async Task OriginalWriterSealsIndependentObservationsAtOneTickWithoutSnapshots()
    {
        var root = Directory.CreateTempSubdirectory("recorder-world-test-");
        try
        {
            var session = new RecordingSession(root.FullName, "fixture", "synthetic");
            var clay = new Stack("(O)330", 0, 1);
            var observed = WorldChangeFacts.Chest<Stack>([clay], [], [], [clay], s => s);
            session.Enqueue("semantic_boundary", new { reason = "inventory_changed" });
            session.Enqueue("debris_list_changed", new { game_tick = 8, location_id = "Farm",
                changes = new[] { new { change = "removed", quantity = WorldChangeFacts.GroundQuantity(null, true, true, 0) } } });
            session.Enqueue("chest_inventory_changed", new { game_tick = 8, location_id = "Farm",
                changes = observed.Changes, related_after = observed.After });
            await session.FinalizeAsync("fixture");
            var events = File.ReadLines(session.EventPath).Select(line => JsonSerializer.Deserialize<JsonElement>(line)).ToArray();
            Assert.Equal(new[] { 1, 2, 3, 4 }, events.Select(row => row.GetProperty("sequence").GetInt32()));
            Assert.All(events, row => Assert.Equal("human_demonstration_event.v1", row.GetProperty("schema_version").GetString()));
            Assert.Equal(JsonValueKind.Null, events[1].GetProperty("payload").GetProperty("changes")[0].GetProperty("quantity").ValueKind);
            Assert.Equal(1, events[2].GetProperty("payload").GetProperty("related_after")[0].GetProperty("quantity").GetInt32());
            Assert.Equal(0, events[3].GetProperty("payload").GetProperty("snapshot_count").GetInt32());
            using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(session.Root, "session-manifest.json")));
            Assert.False(manifest.RootElement.GetProperty("expert_admitted").GetBoolean());
            Assert.Equal(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(session.EventPath))).ToLowerInvariant(),
                manifest.RootElement.GetProperty("event_log").GetProperty("sha256").GetString());
        }
        finally
        {
            root.Delete(true);
        }
    }
}
