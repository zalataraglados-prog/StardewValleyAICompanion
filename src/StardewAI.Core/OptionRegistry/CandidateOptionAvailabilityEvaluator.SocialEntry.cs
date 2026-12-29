using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.State;
using StardewAI.Core.Execution;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.Training;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.OptionRegistry;

public sealed partial class CandidateOptionAvailabilityEvaluator
{
    // This only rejects a direct approach on the current frame. Unknown doors,
    // moving villagers and scheduled departures retain ordinary arrival checks.
    internal static bool ClosedDoorBeforeContact(SnapshotEnvelope snapshot, string map, string name, int x, int y)
    {
        if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(map) ||
            SnapshotGameClockBudgetReader.CurrentTime(snapshot) is not int now ||
            ReadStateFieldIntOptional(snapshot, "time", "total_days") is not int day ||
            !TryReadStrictStateFieldValue(snapshot, "locations", "social_route_date_evidence", out var date) ||
            date.ValueKind != JsonValueKind.Object || ReadString(date, "schema_version") != "social_route_date_evidence.v2" ||
            ReadIntOptional(date, "capture_total_days") != day || ReadIntOptional(date, "capture_time") != now ||
            !date.TryGetProperty("locations", out var maps) || maps.ValueKind != JsonValueKind.Array ||
            maps.EnumerateArray().Where(r => ReadString(r, "location_id") == map).Take(2).ToArray() is not [var row] ||
            !row.TryGetProperty("action_gates", out var gates) || gates.ValueKind != JsonValueKind.Array ||
            !gates.EnumerateArray().Any(g => ReadBool(g, "closed_friendship_entry") == true)) return false;

        if (!TryReadStrictStateFieldValue(snapshot, "npcs", "social_interaction", out var people) ||
            people.ValueKind != JsonValueKind.Array ||
            people.EnumerateArray().Where(r => ReadString(r, "name") == name).Take(2).ToArray() is not [var actor] ||
            ReadString(actor, "location_id") != map || ReadBool(actor, "current_instance_loaded") != true ||
            ReadBool(actor, "has_controller") != false || ReadBool(actor, "is_busy") != false ||
            ReadBool(actor, "ignore_schedule_today") != false || ReadBool(actor, "follow_schedule") != true ||
            ReadBool(actor, "schedule_loaded") != true || ReadString(actor, "schedule_key") is not { Length: > 0 } key ||
            ReadIntOptional(actor, "tile_x") is not int currentX || ReadIntOptional(actor, "tile_y") is not int currentY ||
            !TryReadStrictStateFieldValue(snapshot, "npcs", "schedules", out var schedules) ||
            schedules.ValueKind != JsonValueKind.Array ||
            schedules.EnumerateArray().Where(r => ReadString(r, "name") == name).Take(2).ToArray() is not [var schedule] ||
            ReadString(schedule, "schedule_key") != key ||
            !NpcCurrentLoadedSchedulePresenceResolver.TryActiveEntries(schedule, out var entries)) return false;

        var next = default(JsonElement);
        var last = -1;
        foreach (var entry in entries.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object || ReadIntOptional(entry, "time") is not int time ||
                !NpcCurrentLoadedSchedulePresenceResolver.IsNativeScheduleTime(time) || time <= last) return false;
            if (time > now && next.ValueKind == JsonValueKind.Undefined) next = entry;
            last = time;
        }
        if (next.ValueKind != JsonValueKind.Object || ReadString(next, "target_location_name") != map ||
            ReadIntOptional(next, "target_tile_x") is not int targetX || ReadIntOptional(next, "target_tile_y") is not int targetY ||
            !SocialRouteDateEvidenceIndex.TryReadMap(row, out var room, out _) || !room.AccessibleOnCaptureDate)
            return false;

        return room.ActionGates.Any(g => ReadString(g, "kind") == "door_action" &&
            ReadString(g, "source_property") == "Buildings.Action" && ReadBool(g, "closed_friendship_entry") == true &&
            ReadIntOptional(g, "tile_x") is int dx && ReadIntOptional(g, "tile_y") is int dy &&
            room.OnlyAcrossDoor((x, y), (dx, dy), (currentX, currentY), (targetX, targetY)));
    }
}
