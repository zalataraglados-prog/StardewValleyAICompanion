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
    private static bool CurrentContactRoom(SnapshotEnvelope snapshot, string map, string name,
        out int now, out JsonElement room, out JsonElement person, bool inspectController = false)
    {
        now = 0;
        room = person = default;
        if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(map) ||
            SnapshotGameClockBudgetReader.CurrentTime(snapshot) is not int clock ||
            ReadStateFieldIntOptional(snapshot, "time", "total_days") is not int day ||
            !TryReadStrictStateFieldValue(snapshot, "locations", "social_route_date_evidence", out var date) ||
            date.ValueKind != JsonValueKind.Object || ReadString(date, "schema_version") != "social_route_date_evidence.v2" ||
            ReadIntOptional(date, "capture_total_days") != day || ReadIntOptional(date, "capture_time") != clock ||
            !date.TryGetProperty("locations", out var maps) || maps.ValueKind != JsonValueKind.Array ||
            maps.EnumerateArray().Where(r => ReadString(r, "location_id") == map).Take(2).ToArray() is not [var row] ||
            !row.TryGetProperty("action_gates", out var gates) || gates.ValueKind != JsonValueKind.Array) return false;

        if (!TryReadStrictStateFieldValue(snapshot, "npcs", "social_interaction", out var people) ||
            people.ValueKind != JsonValueKind.Array ||
            people.EnumerateArray().Where(r => ReadString(r, "name") == name).Take(2).ToArray() is not [var actor] ||
            ReadString(actor, "location_id") != map || ReadBool(actor, "current_instance_loaded") != true ||
            ReadBool(actor, "has_controller") is not bool controlled ||
            (!inspectController && controlled) || ReadBool(actor, "is_busy") != false) return false;
        now = clock;
        room = row;
        person = actor;
        return true;
    }

    // A failed trip can compete again only after an observed move. Exclude
    // every gate and unknown action tile when proving a public approach.
    public static bool MovedToPublicStand(SnapshotEnvelope snapshot, string map, string name,
        (int X, int Y) from, (int X, int Y) previous)
    {
        if (!CurrentContactRoom(snapshot, map, name, out _, out var row, out var actor) ||
            ReadBool(actor, "talked_to_today") != false || ReadBool(actor, "is_invisible") != false ||
            ReadBool(actor, "is_sleeping") != false ||
            ReadIntOptional(actor, "tile_x") is not int x || ReadIntOptional(actor, "tile_y") is not int y ||
            (x, y) == previous ||
            !SocialRouteDateEvidenceIndex.TryReadMap(row, out var room, out _) || !room.AccessibleOnCaptureDate)
            return false;
        bool OnMap((int X, int Y) tile) => tile.X >= 0 && tile.X < room.Width && tile.Y >= 0 && tile.Y < room.Height;
        if (!OnMap((x, y)) || !OnMap(from) || !OnMap(previous)) return false;
        var blocked = new System.Collections.Generic.HashSet<(int, int)> { (x, y) };
        foreach (var gate in room.ActionGates)
        {
            if (ReadIntOptional(gate, "tile_x") is not int dx || ReadIntOptional(gate, "tile_y") is not int dy ||
                !OnMap((dx, dy))) return false;
            blocked.Add((dx, dy));
        }
        bool Reach(int col, int line) => room.ShortestDistance(from.X, from.Y, col, line, blocked) is not null;
        return Reach(from.X, from.Y) && (Reach(x - 1, y) || Reach(x + 1, y) || Reach(x, y - 1) || Reach(x, y + 1));
    }

    // With no arrival estimate require both the current and next stands
    // behind the same door. Before the next departure only today's live
    // position matters. A schedule entry never authorizes an interaction.
    internal static bool ClosedDoorBeforeContact(SnapshotEnvelope snapshot, string map, string name,
        int x, int y, int? arrivalMinute = null)
    {
        if (!CurrentContactRoom(snapshot, map, name, out var now, out var row, out var actor,
                inspectController: arrivalMinute.HasValue) ||
            !row.GetProperty("action_gates").EnumerateArray().Any(g => ReadBool(g, "closed_friendship_entry") == true) ||
            ReadBool(actor, "ignore_schedule_today") != false || ReadBool(actor, "follow_schedule") != true ||
            ReadBool(actor, "schedule_loaded") != true || ReadString(actor, "schedule_key") is not { Length: > 0 } key ||
            ReadIntOptional(actor, "tile_x") is not int currentX || ReadIntOptional(actor, "tile_y") is not int currentY ||
            !TryReadStrictStateFieldValue(snapshot, "npcs", "schedules", out var schedules) ||
            schedules.ValueKind != JsonValueKind.Array ||
            schedules.EnumerateArray().Where(r => ReadString(r, "name") == name).Take(2).ToArray() is not [var schedule] ||
            ReadString(schedule, "schedule_key") != key ||
            !NpcCurrentLoadedSchedulePresenceResolver.TryActiveEntries(schedule, out var entries)) return false;

        var current = default(JsonElement);
        var next = default(JsonElement);
        var projected = default(JsonElement);
        var last = -1;
        foreach (var entry in entries.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object || ReadIntOptional(entry, "time") is not int time ||
                !NpcCurrentLoadedSchedulePresenceResolver.IsNativeScheduleTime(time) || time <= last) return false;
            if (time > 0 && time <= now) current = entry;
            if (time > now)
            {
                if (next.ValueKind == JsonValueKind.Undefined) next = entry;
                if (arrivalMinute is int eta && GameClockBudgetPolicy.ClockMinutesBetween(0, time) <= eta)
                {
                    if (string.IsNullOrWhiteSpace(ReadString(entry, "target_location_name"))) return false;
                    projected = entry;
                }
            }
            last = time;
        }
        if (next.ValueKind != JsonValueKind.Object || string.IsNullOrWhiteSpace(ReadString(next, "target_location_name")) ||
            ReadIntOptional(next, "target_tile_x") is not int targetX || ReadIntOptional(next, "target_tile_y") is not int targetY ||
            !SocialRouteDateEvidenceIndex.TryReadMap(row, out var room, out _) || !room.AccessibleOnCaptureDate)
            return false;

        if (arrivalMinute is int arrival)
        {
            if (arrival < GameClockBudgetPolicy.ClockMinutesBetween(0, now)) return false;
            // A native controller can remain attached at a scheduled stop.
            // Never infer arrival from the clock or an empty route alone.
            if (ReadBool(actor, "has_controller") == true &&
                (current.ValueKind != JsonValueKind.Object || ReadString(current, "target_location_name") != map ||
                 ReadIntOptional(current, "target_tile_x") != currentX || ReadIntOptional(current, "target_tile_y") != currentY ||
                 ReadIntOptional(current, "route_count") != 0 || ReadIntOptional(current, "adjacent_route_pixel_distance") != 0))
                return false;
            // A longer trip can span a departure and a return. The return only
            // ends the absence, not the lock on the room. Veto a dedicated
            // trip only when the same closed door cuts off both stands below.
            (targetX, targetY) = (currentX, currentY);
            if (projected.ValueKind == JsonValueKind.Object)
            {
                if (ReadString(projected, "target_location_name") != map ||
                    ReadIntOptional(projected, "target_tile_x") is not int px ||
                    ReadIntOptional(projected, "target_tile_y") is not int py) return false;
                (targetX, targetY) = (px, py);
            }
        }
        else if (ReadString(next, "target_location_name") != map)
            return false;

        return room.ActionGates.Any(g => ReadString(g, "kind") == "door_action" &&
            ReadString(g, "source_property") == "Buildings.Action" && ReadBool(g, "closed_friendship_entry") == true &&
            ReadIntOptional(g, "tile_x") is int dx && ReadIntOptional(g, "tile_y") is int dy &&
            room.OnlyAcrossDoor((x, y), (dx, dy), (currentX, currentY), (targetX, targetY)));
    }
}
