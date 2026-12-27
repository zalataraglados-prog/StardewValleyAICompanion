using System;
using System.Collections.Generic;
using System.Text.Json;
using StardewAI.Contracts.Execution;
using StardewAI.Core.Execution;
using StardewAI.Core.Infrastructure;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.OptionRegistry;

public sealed partial class CandidateOptionAvailabilityEvaluator
{
    private static bool RouteDatePermitsEntry(JsonElement gate) =>
        ReadBool(gate, "allowed_on_capture_date") != false &&
        ReadBool(gate, "adventure_guild_notice") != true &&
        ReadBool(gate, "wizard_house_locked") != true &&
        ReadBool(gate, "festival_closed") != true &&
        ReadBool(gate, "seed_shop_wednesday_closed") != true &&
        ReadBool(gate, "fish_shop_gone_fishing_closed") != true &&
        (ReadBool(gate, "friendship_allowed") != false || ReadBool(gate, "green_rain_override") == true) &&
        string.IsNullOrWhiteSpace(ReadString(gate, "unresolved_reason"));

    // A door i is crossed at firstFinish + offset[i]. Intersect the translated
    // windows, so repricing the first walk or doing earlier work shifts every gate.
    private sealed class ProjectedGateWindow
    {
        private int earliest;
        private int latest = GameClockBudgetPolicy.ClockMinutesBetween(0, GameClockBudgetPolicy.DayEndTime);

        internal void Include(TransparentRouteEdge edge, int? offset)
        {
            var source = edge.Source;
            if (source.ValueKind != JsonValueKind.Object) return;
            var gate = source.TryGetProperty("gate", out var nested) && nested.ValueKind == JsonValueKind.Object
                ? nested : source;
            var opens = ReadNullableInt(gate, "effective_open_time") ?? ReadNullableInt(gate, "open_time")
                ?? ReadNullableInt(source, "open_time");
            var closes = ReadNullableInt(gate, "effective_close_time") ?? ReadNullableInt(gate, "close_time")
                ?? ReadNullableInt(source, "close_time");
            if (opens is null && closes is null) return;
            if (!RouteDatePermitsEntry(gate))
            {
                latest = -1;
                return;
            }
            // Only a live override for this door can remove its nominal hours.
            // Town key ownership on the player alone is not such a projection.
            if (ReadBool(gate, "allowed_now") == true && ReadBool(gate, "time_unrestricted_on_capture_date") == true)
                return;
            IncludeHours(opens, closes, offset);
        }

        internal void IncludeHours(int? opens, int? closes, int? offset)
        {
            if (offset is not int elapsed || !Valid(opens) || !Valid(closes))
            {
                latest = -1;
                return;
            }
            if (opens is int open)
                earliest = Math.Max(earliest, GameClockBudgetPolicy.ClockMinutesBetween(0, open) - elapsed);
            if (closes is int close)
                latest = Math.Min(latest, GameClockBudgetPolicy.ClockMinutesBetween(0, close) - elapsed - 1);
        }

        private static bool Valid(int? time) =>
            time is null || time is >= 0 and <= GameClockBudgetPolicy.DayEndTime && time % 100 < 60;

        internal void AppendTo(List<SmallModelActionParameter> parameters)
        {
            if (earliest > 0)
                parameters.Add(Parameter(ConnectorRouteExecutionBudgetPolicy.EarliestGateFinish, earliest.ToString()));
            if (latest < GameClockBudgetPolicy.ClockMinutesBetween(0, GameClockBudgetPolicy.DayEndTime))
                parameters.Add(Parameter(ConnectorRouteExecutionBudgetPolicy.LatestGateFinish, latest.ToString()));
        }
    }
}
