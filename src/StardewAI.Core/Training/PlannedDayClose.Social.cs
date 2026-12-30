using System;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Training;

public sealed partial class PlannedDayClose
{
    // Negative evidence only: never replace a live target with a schedule
    // endpoint, or count a planned return as proof that the NPC will be there.
    internal bool AllowsSocialTrip(PolicyEventCandidatePrediction row, int arrival, int onward,
        ref (int? Earliest, int Latest) window, bool waiting = false)
    {
        string Value(string name) => row.Parameters.FirstOrDefault(p => p.Name == name)?.Value ?? "";
        if (row.Kind != "route_connector_tile") return true;
        // A quest may wrap the very same live NPC route. Its purpose changes,
        // not the time at which the contact leaves the destination.
        var questContact = row.OptionId == "quest.advance" &&
            Value("quest_interaction_kind") is "report" or "offer_item" or "gift" &&
            Value("quest_candidate_id") is { Length: > 0 } id && id == Value("continuation.quest_candidate_id");
        if (!questContact && !row.OptionId.StartsWith("social.", StringComparison.Ordinal)) return true;
        // The wait slice buys no travel. Even standing at the gate, the
        // visitor cannot enter before reopening and still owes the suffix.
        if (waiting)
        {
            if (!ScheduledRouteWaitPolicy.IsDeferredNativeGate(row) || row.NextOpenTime is not int opens ||
                opens != row.ScheduledStartTime || opens != row.EffectiveOpenTime ||
                opens <= clock || opens > GameClockBudgetPolicy.DayEndTime || opens % 100 >= 60) return true;
            onward = ConnectorRouteExecutionBudgetPolicy.UnpaidMinutes(row.Parameters);
            if (onward > GameClockBudgetPolicy.ClockMinutesBetween(opens, GameClockBudgetPolicy.DayEndTime)) return true;
            arrival = GameClockBudgetPolicy.ClockMinutesBetween(0, opens) + onward;
        }
        var map = Value("continuation.target_location");
        var name = Value("continuation.npc_name");
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(map) ||
            map == ReadStateFieldString(snapshot, "player", "location_id") ||
            Value("continuation.option_id") != row.OptionId ||
            Value("social_route.position_source") != "npcs.social_interaction.current_loaded_instance" ||
            !int.TryParse(Value("social_route.remaining_connector_count"), out var hops) || hops < 1 ||
            (hops == 1 ? Value("expected_target_location") != map : onward <= 0 || Value("route.projected_end_map") != map) ||
            !NpcCurrentScheduleSnapshotAuditor.TryReadFieldValue(snapshot, "npcs", "schedules", out var schedules) ||
            schedules.ValueKind != JsonValueKind.Array)
            return true;

        var matches = schedules.EnumerateArray().Where(s => ReadString(s, "name") == name).Take(2).ToArray();
        if (matches is not [var active] || string.IsNullOrWhiteSpace(ReadString(active, "schedule_key")) ||
            !NpcCurrentLoadedSchedulePresenceResolver.TryActiveEntries(active, out var entries))
            return true;

        var gateFloor = hops > 1
            ? ReadOrdinalParameterInt(row.Parameters, ConnectorRouteExecutionBudgetPolicy.SocialArrivalFloor) ?? 0 : 0;
        arrival = Math.Max(arrival, gateFloor);

        // Compare the final entrance and the whole journey, even when only
        // the first connector will be dispatched from this snapshot.
        var end = hops > 1 ? "route.projected_end_" : "expected_arrival_tile_";
        if (!waiting && int.TryParse(Value(end + "x"), out var x) && int.TryParse(Value(end + "y"), out var y) &&
            CandidateOptionAvailabilityEvaluator.ClosedDoorBeforeContact(snapshot, map, name, x, y, arrival))
            return false;

        // NPC.checkSchedule queues a departure, not an arrival. Seeing an NPC
        // in transit does not cancel that order. A later return ends the veto;
        // a possible delay never extends the window for a dedicated journey.
        int previous = -1;
        int? awayFrom = null;
        var earliest = 0;
        var latest = GameClockBudgetPolicy.ClockMinutesBetween(0, GameClockBudgetPolicy.DayEndTime);
        foreach (var entry in entries.EnumerateArray())
        {
            var target = ReadString(entry, "target_location_name");
            if (string.IsNullOrWhiteSpace(target) ||
                ReadNullableInt(entry, "time") is not int time || time <= previous ||
                !NpcCurrentLoadedSchedulePresenceResolver.IsNativeScheduleTime(time))
                return true; // Do not use a partial sequence: a missing row could be a return.
            previous = time;
            if (time == 0) continue; // Initial placement, not a departure.
            var at = GameClockBudgetPolicy.ClockMinutesBetween(0, time);
            if (target != map)
            {
                awayFrom ??= at;
                continue;
            }
            if (awayFrom is int start)
            {
                if (arrival >= at) earliest = at;
                // Reaching the map entrance at departure is already too late.
                else latest = Math.Min(latest, start - 1);
            }
            awayFrom = null;
        }
        if (awayFrom.HasValue) latest = Math.Min(latest, awayFrom.Value - 1);
        if (arrival > latest) return false;
        if (waiting) return true; // Never turn a future contact window into a wait dispatch window.

        // Keep only the admissible interval containing this ETA. A dispatch
        // slipping across an absence must rebind even if a later return exists.
        // A compulsory stop already prevents early arrival. Do not require
        // the first leg itself to wait until after a scheduled return.
        if (earliest > gateFloor && earliest > onward) window.Earliest = Math.Max(window.Earliest ?? 0, earliest - onward);
        window.Latest = Math.Min(window.Latest, latest - onward);
        return true;
    }
}
