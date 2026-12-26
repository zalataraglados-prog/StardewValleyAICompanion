using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Locations;
using StardewValley.Menus;

namespace StardewAI.DemonstrationRecorder;

public sealed partial class ModEntry
{
    private readonly ConditionalWeakTable<object, ReceiverFacts> receiverFacts = new();
    private readonly ShippingSettlementFacts shippingSettlements = new();

    private void SubscribeReceivers(IModHelper helper)
    {
        helper.Events.GameLoop.UpdateTicking += (_, _) => ObserveReceivers();
        helper.Events.GameLoop.UpdateTicked += (_, _) =>
        {
            ObserveReceivers(recheck: true);
            // The overnight page may already be active when recording starts.
            if (active is not null && Game1.activeClickableMenu is ShippingMenu menu)
                RecordShippingSettlement(menu);
        };
        helper.Events.Player.InventoryChanged += (_, e) =>
        {
            if (e.IsLocalPlayer) ObserveReceivers(recheck: true);
        };
        helper.Events.World.ObjectListChanged += (_, e) =>
        {
            if (active is not null && Context.IsWorldReady && ReferenceEquals(e.Location, Game1.currentLocation))
                ObserveReceivers(discover: true);
        };
        helper.Events.Display.MenuChanged += (_, e) =>
        {
            if (e.NewMenu is ShippingMenu menu) RecordShippingSettlement(menu);
            else if (e.NewMenu is ItemGrabMenu { shippingBin: true } && e.OldMenu is not ItemGrabMenu { shippingBin: true })
                ObserveReceivers(shippingOpened: true);
        };
    }

    private void RecordShippingSettlement(ShippingMenu menu)
    {
        var session = active;
        if (session is null || (!Context.IsWorldReady && !Game1.showingEndOfNightStuff) ||
            !Context.IsMainPlayer || Context.IsMultiplayer || Game1.IsMultiplayer || Game1.server is not null)
            return;

        var settlement = shippingSettlements.ReadOnce<ShippingMenu, Item>(session, menu, ShippingMenu.total_category,
            static i => new(i.QualifiedItemId, i.Quality, i.Stack));
        if (settlement is null) return;
        session.Enqueue("shipping_settlement_observed", new
        {
            game_tick = (long)Game1.ticks, year = Game1.year, season = Game1.currentSeason,
            day = Game1.dayOfMonth, time = Game1.timeOfDay,
            menu_reference_id = worldReferences.GetOrCreateValue(session).Id(menu),
            settlement
        });
    }

    private void ObserveReceivers(bool discover = false, bool recheck = false, bool shippingOpened = false)
    {
        var session = active;
        if (session is null || !Context.IsWorldReady || Game1.currentLocation is not { } location ||
            !ObserveHere(location)) return;

        var facts = receiverFacts.GetOrCreateValue(session);
        var refs = worldReferences.GetOrCreateValue(session);
        var player = Game1.player;
        var center = player.TilePoint;
        var tick = (long)Game1.ticks;
        var time = Game1.timeOfDay;
        var movedOrClockChanged = facts.BeginSample(refs.Id(location), Game1.stats.DaysPlayed, center.X, center.Y, time);

        ReceiverFacts.Stack? Read(Item? item) => item is null ? null :
            new(refs.Id(item), item.QualifiedItemId, item.Quality, item.Stack);

        void ObserveMachine(int x, int y)
        {
            var tile = new Vector2(x, y);
            ReceiverFacts.Machine? state = null;
            if (location.objects.TryGetValue(tile, out var machine) && machine.TileLocation == tile &&
                machine.bigCraftable.Value)
            {
                var id = refs.Id(machine);
                if (facts.IsTracked(x, y, id, machine.QualifiedItemId) || machine.GetMachineData() is not null)
                {
                    // Last input isn't a consumed quantity. Held output needn't be ready.
                    state = new(id, machine.QualifiedItemId, Read(machine.lastInputItem.Value),
                        machine.lastOutputRuleId.Value, Read(machine.heldObject.Value),
                        machine.MinutesUntilReady, machine.readyForHarvest.Value);
                }
            }
            if (facts.ObserveMachine(x, y, tick, state) is { } change)
                session.Enqueue("machine_state_observed", new
                {
                    game_tick = tick, location_id = location.NameOrUniqueName, time, machine = change
                });
        }

        if (movedOrClockChanged || discover)
        {
            const int radius = ReceiverFacts.Radius;
            for (int y = center.Y - radius; y <= center.Y + radius; y++)
            for (int x = center.X - radius; x <= center.X + radius; x++)
                ObserveMachine(x, y);
        }
        else if (recheck)
        {
            // Readiness can change independently of the clock and inventory.
            foreach (var (x, y) in facts.TrackedTiles) ObserveMachine(x, y);
        }

        // Native farm and island shipping both append to the same wallet inventory,
        // including left-click deposits that never open an ItemGrabMenu.
        if (location is not (Farm or IslandWest)) return;
        var farm = location as Farm ?? Game1.getFarm();
        var inventory = farm.getShippingBin(player);
        var stamp = new ReceiverFacts.BinStamp(refs.Id(inventory), player.team.useSeparateWallets.Value,
            inventory.LastTickSlotChanged, inventory.Count);
        if (!facts.NeedsBinRead(stamp, shippingOpened)) return;

        var slots = new ReceiverFacts.Shipment?[inventory.Count];
        for (int i = 0; i < slots.Length; i++)
        {
            var item = inventory[i];
            if (Read(item) is not { stack: > 0 } stack) continue;
            slots[i] = new(stack, (item as StardewValley.Object)?.sellToStorePrice(-1L));
        }
        if (facts.ObserveBin(stamp, tick, shippingOpened, slots) is { } bin)
            session.Enqueue("shipping_bin_observed", new
            {
                game_tick = tick, location_id = location.NameOrUniqueName, time, bin
            });
    }
}
