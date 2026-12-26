using System.Runtime.CompilerServices;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;
using StardewValley.Menus;
using StardewValley.Objects;

namespace StardewAI.DemonstrationRecorder;

public sealed partial class ModEntry
{
    private readonly ConditionalWeakTable<object, WorldReferences> worldReferences = new();

    private void SubscribeWorldChanges(IModHelper helper)
    {
        SubscribeReceivers(helper);
        helper.Events.Display.MenuChanged += RecordChestOpening;
        helper.Events.World.ChestInventoryChanged += RecordChestChange;
        helper.Events.World.DebrisListChanged += RecordDebrisChange;
    }

    private static bool ObserveHere(GameLocation location) =>
        Context.IsWorldReady && Context.IsMainPlayer && !Context.IsMultiplayer &&
        !Game1.IsMultiplayer && Game1.server is null && ReferenceEquals(location, Game1.currentLocation);

    private void RecordChestOpening(object? sender, MenuChangedEventArgs e)
    {
        var session = active;
        if (session is null || e.NewMenu is not ItemGrabMenu menu || menu.shippingBin ||
            menu.source != ItemGrabMenu.source_chest || Game1.currentLocation is not { } location ||
            !ObserveHere(location) || (menu.sourceItem ?? menu.context) is not Chest chest ||
            !chest.playerChest.Value || chest.fridge.Value || chest.giftbox.Value ||
            chest.SpecialChestType is not (Chest.SpecialChestTypes.None or Chest.SpecialChestTypes.BigChest) ||
            !string.IsNullOrWhiteSpace(chest.GlobalInventoryId) || string.IsNullOrWhiteSpace(location.NameOrUniqueName) ||
            !location.objects.TryGetValue(chest.TileLocation, out var placed) || !ReferenceEquals(placed, chest))
            return;

        static WorldChangeFacts.ChestMenu Source(ItemGrabMenu? m) =>
            new(m?.sourceItem, m?.context, m?.ItemsToGrabMenu?.actualInventory);

        var slots = WorldChangeFacts.OpeningSlots<Item>(Source(menu), Source(e.OldMenu as ItemGrabMenu),
            chest, chest.Items, i => new(i.QualifiedItemId, i.Quality, i.Stack));
        if (slots is null) return;
        session.Enqueue("chest_inventory_opened", new
        {
            game_tick = (long)Game1.ticks,
            location_id = location.NameOrUniqueName,
            time = Game1.timeOfDay,
            container = DescribeChest(session, location, chest),
            slots
        });
    }

    private object DescribeChest(object session, GameLocation location, Chest chest)
    {
        var tile = chest.TileLocation;
        var locationId = location.NameOrUniqueName;
        var verified = location.objects.TryGetValue(tile, out var atTile) && ReferenceEquals(atTile, chest);
        var sharedId = !string.IsNullOrWhiteSpace(chest.GlobalInventoryId) ? chest.GlobalInventoryId :
            chest.SpecialChestType == Chest.SpecialChestTypes.JunimoChest ? FarmerTeam.GlobalInventoryId_JunimoChest : null;
        var identity = WorldChangeFacts.Storage(locationId, (int)tile.X, (int)tile.Y,
            verified && chest.playerChest.Value && !chest.giftbox.Value, sharedId);

        // SMAPI tracks Chest.Items. GetItemsForPlayer can create a global or
        // per-wallet inventory and isn't necessarily the list that changed.
        var items = chest.Items;
        var matchesNode = identity.Kind == "shared"
            ? Game1.player.team.globalInventories.TryGetValue(sharedId!, out var shared) && ReferenceEquals(items, shared)
            : identity.Kind == "placed" && chest.SpecialChestType != Chest.SpecialChestTypes.MiniShippingBin;
        return new
        {
            kind = identity.Kind, node_id = identity.Node,
            reference_id = worldReferences.GetOrCreateValue(session).Id(chest),
            object_at_tile_verified = verified,
            tile_x = verified ? (int?)tile.X : null, tile_y = verified ? (int?)tile.Y : null,
            qualified_item_id = chest.QualifiedItemId, special_type = chest.SpecialChestType.ToString(),
            player_chest = chest.playerChest.Value, fridge = chest.fridge.Value,
            observed_inventory = "chest_items", inventory_matches_node = matchesNode
        };
    }

    private void RecordChestChange(object? sender, ChestInventoryChangedEventArgs e)
    {
        var session = active;
        if (session is null || !ObserveHere(e.Location)) return;

        var observed = WorldChangeFacts.Chest<Item>(e.Added, e.Removed,
            e.QuantityChanged.Select(c => (c.Item, c.OldSize, c.NewSize)), e.Chest.Items,
            i => new(i.QualifiedItemId, i.Quality, i.Stack));
        session.Enqueue("chest_inventory_changed", new
        {
            game_tick = (long)Game1.ticks,
            location_id = e.Location.NameOrUniqueName,
            time = Game1.timeOfDay,
            container = DescribeChest(session, e.Location, e.Chest),
            changes = observed.Changes,
            related_after = observed.After
        });
    }

    private void RecordDebrisChange(object? sender, DebrisListChangedEventArgs e)
    {
        var session = active;
        if (session is null || !ObserveHere(e.Location)) return;
        var references = worldReferences.GetOrCreateValue(session);
        var changes = new List<object>();
        void Observe(Debris debris, bool removed)
        {
            var type = debris.debrisType.Value;
            var item = debris.item;
            if (item is null && type is not (Debris.DebrisType.OBJECT or Debris.DebrisType.RESOURCE or Debris.DebrisType.ARCHAEOLOGY))
                return;
            var rawId = debris.itemId.Value;
            var id = item?.QualifiedItemId ?? (string.IsNullOrWhiteSpace(rawId) ? null : ItemRegistry.QualifyItemId(rawId));
            var chunks = debris.Chunks.Select(c => new
            {
                pixel_x = c.position.X, pixel_y = c.position.Y,
                tile_x = (int)MathF.Floor((c.position.X + 32f) / Game1.tileSize),
                tile_y = (int)MathF.Floor((c.position.Y + 32f) / Game1.tileSize)
            }).ToArray();
            var units = id is not null && type is Debris.DebrisType.OBJECT or Debris.DebrisType.RESOURCE;
            var quantity = WorldChangeFacts.GroundQuantity(item?.Stack, removed, units, chunks.Length);
            changes.Add(new
            {
                change = removed ? "removed" : "added", reference_id = references.Id(debris),
                debris_type = type.ToString(), item_id = rawId, qualified_item_id = id,
                quality = item?.Quality ?? (removed || !units ? (int?)null : debris.itemQuality),
                quantity, quantity_basis = quantity is null ? "unknown" : item is null ? "unit_chunks" : "item_stack",
                item = item is null ? null : ItemAnchor(item),
                position_known = chunks.Length != 0, chunks
            });
        }
        foreach (var debris in e.Added) Observe(debris, false);
        foreach (var debris in e.Removed) Observe(debris, true);
        if (changes.Count == 0) return;
        session.Enqueue("debris_list_changed", new
        {
            game_tick = (long)Game1.ticks, location_id = e.Location.NameOrUniqueName,
            time = Game1.timeOfDay, changes = changes.ToArray()
        });
    }

    // Session-local correlation only. No reference survives because of the recorder.
    private sealed class WorldReferences
    {
        private sealed record Token(long Value);
        private readonly ConditionalWeakTable<object, Token> ids = new();
        private long next;
        public long Id(object instance) => ids.GetValue(instance, _ => new Token(++next)).Value;
    }
}
