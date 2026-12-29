using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Infrastructure;

internal static class EntryGiftCapacity
{
    // Inspect the actual next map, never the itinerary's final destination.
    internal static bool Applies(string optionId, string? next) =>
        optionId == "executor.traverse_connector" && VanillaBasicQuestEventRouteCatalog.HasEntryGift(next);

    internal static string? Block(SnapshotEnvelope snapshot, string optionId, SmallModelActionParameter[] args)
    {
        if (optionId != "executor.traverse_connector") return null;
        var next = args.FirstOrDefault(p => p.Name == "expected_target_location")?.Value;
        if (!Applies(optionId, next) || DailyPlanResourceBudget.KnownEmptySlots(snapshot) is not int slots)
            return null;
        var route = Active(snapshot, next, slots);
        return route is null ? null : "entry_event_requires_inventory_space:" + route.EventId;
    }

    // This quote permits a comparison at an existing chest, not a pickup,
    // a diversion to an event or a hard block on entering the next map.
    internal static VanillaBasicQuestEventRoute? Preparation(SnapshotEnvelope snapshot)
    {
        if (DailyPlanResourceBudget.KnownEmptySlots(snapshot) is not int free || free <= 0 ||
            Active(snapshot, null, null) is not { WorkingSlotsAfterEntry: > 0 } route)
            return null;
        var spare = free - route.RequiredEntrySlots - route.WorkingSlotsAfterEntry;
        return spare < 0 || spare == 0 && NearbyNewStack(snapshot) ? route : null;
    }

    // Count at most one nearby stack for this soft preference. A loose chunk
    // has not entered the bag and never increases the material ledger.
    private static bool NearbyNewStack(SnapshotEnvelope snapshot)
    {
        if (ReadStateFieldIntOptional(snapshot, "player", "tile_x") is not int x ||
            ReadStateFieldIntOptional(snapshot, "player", "tile_y") is not int y ||
            !TryReadStrictStateFieldValue(snapshot, "current_location", "debris", out var debris) ||
            debris.ValueKind != JsonValueKind.Array) return false;
        return debris.EnumerateArray().Any(row => row.ValueKind == JsonValueKind.Object &&
            ReadString(row, "debris_type") == "RESOURCE" && ReadNullableBool(row, "is_sinking") == false &&
            ReadString(row, "pickup_executor_status") == "covered_by_current_location_debris_pickup" &&
            ReadString(row, "item_projection_status") == "exact_item_registry_projection" &&
            ReadString(row, "qualified_item_id") is { Length: > 0 } id &&
            ReadNullableInt(row, "item_quality") is int quality && quality >= 0 &&
            row.TryGetProperty("chunks", out var chunks) && chunks.ValueKind == JsonValueKind.Array &&
            ReadNullableInt(row, "chunk_count") == chunks.GetArrayLength() &&
            chunks.EnumerateArray().Any(c => c.ValueKind == JsonValueKind.Object &&
                ReadNullableInt(c, "tile_x") is int cx && ReadNullableInt(c, "tile_y") is int cy &&
                System.Math.Abs((long)cx - x) + System.Math.Abs((long)cy - y) <= 1) &&
            new PickupStack(quality).ExistingRoom(snapshot, id) is { Room: 0 });
    }

    internal static VanillaBasicQuestEventRoute? AvailableIntroduction(SnapshotEnvelope snapshot) =>
        DailyPlanResourceBudget.KnownEmptySlots(snapshot) is int free &&
        Active(snapshot, null, null) is { IntroducesNpc.Length: > 0 } route && free >= route.RequiredEntrySlots
            ? route : null;

    private static VanillaBasicQuestEventRoute? Active(SnapshotEnvelope snapshot, string? next, int? slots)
    {
        if (snapshot.GameVersion != "1.6.15" ||
            !TryReadStrictStateFieldValue(snapshot, "time", "time", out var clock) ||
            clock.ValueKind != JsonValueKind.Number || !clock.TryGetInt32(out var now) ||
            !TryReadStrictStateFieldValue(snapshot, "player", "story_event", out var story) ||
            story.ValueKind != JsonValueKind.Object || ReadNullableBool(story, "active") != false ||
            !TryReadStrictStateFieldValue(snapshot, "quests", "active_quests", out var quests) ||
            quests.ValueKind != JsonValueKind.Array ||
            !TryReadStrictStateFieldValue(snapshot, "quests", "mail_received", out var mail) ||
            mail.ValueKind != JsonValueKind.Array)
            return null;

        // The letter creates a base Quest with accepted=false. Completion removes
        // it. Mail alone would incorrectly close the route on all later visits.
        foreach (var q in quests.EnumerateArray())
        {
            if (q.ValueKind == JsonValueKind.Object && ReadNullableInt(q, "quest_type") == 1 &&
                ReadNullableBool(q, "completed") == false && ReadNullableBool(q, "hidden") == false &&
                ReadNullableBool(q, "destroy") == false && ReadNullableBool(q, "daily_quest") == false &&
                VanillaBasicQuestEventRouteCatalog.TryGet(ReadString(q, "id"), ReadString(q, "runtime_type"), out var route) &&
                (next is null || next == route.TargetLocation) && (!slots.HasValue || slots < route.RequiredEntrySlots) &&
                route.InWindow(now) &&
                mail.EnumerateArray().Any(item => item.ValueKind == JsonValueKind.String && item.ValueEquals(route.RequiredMailId)))
                return route;
        }
        return null;
    }
}
