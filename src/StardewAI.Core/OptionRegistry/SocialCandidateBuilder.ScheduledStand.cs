using System;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.State;
using StardewAI.Core.Execution;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.Training;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.OptionRegistry;

public static partial class SocialCandidateBuilder
{
    private static CandidateTile? IncomingStand(SnapshotEnvelope snapshot, JsonElement[] residents, int x, int y)
    {
        if (residents.Where(r => ReadNullableInt(r, "tile_x") == x && ReadNullableInt(r, "tile_y") == y)
                .Take(2).ToArray() is not [var npc] ||
            !ReadBool(npc, "has_controller") || !ReadBool(npc, "is_busy") || !ReadBool(npc, "follow_schedule") ||
            !ReadBool(npc, "schedule_loaded") || !TryReadBool(npc, "ignore_schedule_today", out var ignore) || ignore ||
            ReadString(npc, "name") is not { Length: > 0 } name ||
            ReadNullableInt(npc, "facing_direction") is not int direction || direction is < 0 or > 3 ||
            SnapshotGameClockBudgetReader.CurrentTime(snapshot) is not int now ||
            new NpcCurrentLoadedSchedulePresenceResolver().Resolve(snapshot, name).Presence is not { } schedule ||
            schedule.SelectedScheduleKey != ReadString(npc, "schedule_key") ||
            !NpcCurrentScheduleSnapshotAuditor.TryReadFieldValue(snapshot, "npcs", "schedules", out var rows))
            return null;

        var row = rows.EnumerateArray().Single(r => ReadString(r, "name") == name);
        if (!NpcCurrentLoadedSchedulePresenceResolver.TryActiveEntries(row, out var entries)) return null;
        var leg = entries.EnumerateArray().LastOrDefault(entry => ReadInt(entry, "time") <= now);
        if (leg.ValueKind != JsonValueKind.Object || ReadInt(leg, "time") <= 0 || ReadInt(leg, "route_count") < 1 ||
            ReadString(leg, "target_location_name") != ReadString(npc, "location_id")) return null;
        var (dx, dy) = direction switch { 0 => (0, -1), 1 => (1, 0), 2 => (0, 1), _ => (-1, 0) };
        return ReadNullableInt(leg, "target_tile_x") == x + dx && ReadNullableInt(leg, "target_tile_y") == y + dy
            ? new CandidateTile(x + dx, y + dy) : null;
    }

    public const string HoldLegParameter = "social_route.hold_loaded_leg";
    public sealed record ScheduledStand(string Leg, int X, int Y, int Distance, int WindowMinutes)
    {
        public int WalkMinutes => ConnectorRouteExecutionBudgetPolicy.WalkMinutes(Distance);
        public bool HasWaitWindow => WalkMinutes +
            GameClockBudgetPolicy.TicksToGameMinutes(CandidateOptionAvailabilityEvaluator.SocialContinuationRetryTicks) < WindowMinutes;
    }

    public static ScheduledStand? ShorterTalkApproach(SnapshotEnvelope snapshot, string name, string map,
        int standX, int standY, int distance, int reserve, int retries, bool allowFirstDeparture = false)
    {
        if (retries is < 0 or >= CandidateOptionAvailabilityEvaluator.MaxSocialContinuationRetryCount ||
            CurrentLegStand(snapshot, name, map, allowDepartureWait: false, allowFirstDeparture: allowFirstDeparture) is not { Distance: > 0, HasWaitWindow: true } stand ||
            stand.Distance >= distance ||
            ActionQueueCompiler.HomewardMinutes(snapshot, map, standX, standY, out _) is not int original ||
            original > reserve || ActionQueueCompiler.HomewardMinutes(snapshot, map, stand.X, stand.Y, out _) is not int home ||
            home > original)
            return null;
        return stand;
    }

    // A staging point for a walk or a bounded wait, never a substitute for live contact geometry.
    public static ScheduledStand? CurrentLegStand(SnapshotEnvelope snapshot, string name, string map) =>
        CurrentLegStand(snapshot, name, map, allowDepartureWait: false);

    internal static ScheduledStand? CurrentLegStand(SnapshotEnvelope snapshot, string name, string map, bool allowDepartureWait,
        bool allowFirstDeparture = false)
    {
        if (string.IsNullOrWhiteSpace(map) || map != ReadStateFieldString(snapshot, "player", "location_id") ||
            ReadStateFieldIntOptional(snapshot, "player", "tile_x") is null ||
            ReadStateFieldIntOptional(snapshot, "player", "tile_y") is null ||
            SnapshotGameClockBudgetReader.CurrentTime(snapshot) is not int now ||
            !ReadableStatus(ReadStateFieldStatus(snapshot, "locations", "collision_grid")) ||
            !NpcCurrentScheduleSnapshotAuditor.TryReadFieldValue(snapshot, "locations", "route_action_branch_coverage", out var coverage) ||
            coverage.ValueKind != JsonValueKind.Object || ReadString(coverage, "location_id") != map)
            return null;

        if (!NpcCurrentScheduleSnapshotAuditor.TryReadFieldValue(snapshot, "npcs", "social_interaction", out var rows) ||
            rows.ValueKind != JsonValueKind.Array ||
            rows.EnumerateArray().Where(r => r.ValueKind == JsonValueKind.Object && ReadString(r, "name") == name)
                .Take(2).ToArray() is not [var npc] ||
            ReadString(npc, "location_id") != map || !ReadBool(npc, "current_instance_loaded") ||
            !ReadBool(npc, "has_controller") || !TryReadBool(npc, "is_busy", out var busy) || (!busy && !allowDepartureWait) || !ReadBool(npc, "follow_schedule") ||
            !ReadBool(npc, "schedule_loaded") || !TryReadBool(npc, "ignore_schedule_today", out var ignore) || ignore ||
            ReadNullableInt(npc, "tile_x") is not int x || ReadNullableInt(npc, "tile_y") is not int y)
            return null;

        if (new NpcCurrentLoadedSchedulePresenceResolver().Resolve(snapshot, name).Presence is not { } projection ||
            projection.SelectedScheduleKey != ReadString(npc, "schedule_key") ||
            !NpcCurrentScheduleSnapshotAuditor.TryReadFieldValue(snapshot, "npcs", "schedules", out var schedules))
            return null;

        // Resolve only the current same-map leg. A future visit cannot authorize a wait.
        var active = schedules.EnumerateArray().Single(r => ReadString(r, "name") == name);
        if (!NpcCurrentLoadedSchedulePresenceResolver.TryActiveEntries(active, out var entries)) return null;
        var index = entries.GetArrayLength() - 1;
        while (index > 0 && ReadInt(entries[index], "time") > now) index--;
        // The first departure has no previous row. It can justify a cheaper
        // walking prefix once the actor is seen moving on the destination map.
        // It never authorizes a wait, an initial placement, or a future departure.
        if (index == 0)
        {
            if (!allowFirstDeparture || allowDepartureWait || !busy ||
                ReadInt(entries[0], "time") <= 0 || ReadInt(entries[0], "time") > now) return null;
        }
        else if (ReadString(entries[index - 1], "target_location_name") != map ||
            ReadInt(entries[index - 1], "route_count") != 0)
            return null;
        if (projection.Windows.SingleOrDefault(w => w.ScheduleEntryOrdinal == index) is not
                { IsInitialPosition: false, HasStableInterval: true, EndpointBehaviorComplete: true } window ||
            window.LocationName != map || now >= window.WindowEndTimeExclusive)
            return null;
        var leg = entries[index];
        // The clock can tick before the NPC takes the first step. Only the
        // single blocked-room retry may bridge that exact departure at its origin.
        if (!busy && (now != ReadInt(leg, "time") ||
            ReadNullableInt(entries[index - 1], "target_tile_x") != x ||
            ReadNullableInt(entries[index - 1], "target_tile_y") != y))
            return null;
        var count = ReadInt(leg, "route_count");
        var remaining = Math.Abs((long)x - window.TileX) + Math.Abs((long)y - window.TileY);
        if (remaining == 0 || remaining > count ||
            ReadInt(leg, "adjacent_route_pixel_distance") != (count - 1L) * 64)
            return null;
        var stand = SelectReachableStandTile(snapshot, window.TileX, window.TileY, map, staging: true);
        if (stand.Tile is not { } tile) return null;
        var key = FormattableString.Invariant($"{projection.SelectedScheduleKey}:{index}:{ReadInt(leg, "time")}:{window.WindowEndTimeExclusive}:{window.TileX},{window.TileY}");
        return new(key, tile.X, tile.Y, stand.RouteDistance,
            GameClockBudgetPolicy.ClockMinutesBetween(now, window.WindowEndTimeExclusive));
    }
}
