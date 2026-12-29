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
        if (!Applies(optionId, next) || snapshot.GameVersion != "1.6.15" ||
            DailyPlanResourceBudget.KnownEmptySlots(snapshot) is not int slots ||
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
                next == route.TargetLocation && slots < route.RequiredEntrySlots && route.InWindow(now) &&
                mail.EnumerateArray().Any(item => item.ValueKind == JsonValueKind.String && item.ValueEquals(route.RequiredMailId)))
                return "entry_event_requires_inventory_space:" + route.EventId;
        }
        return null;
    }
}
