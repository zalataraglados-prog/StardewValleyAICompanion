using System;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Core.Execution;
using StardewAI.Core.Infrastructure;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.OptionRegistry;

public sealed partial class CandidateOptionAvailabilityEvaluator
{
    private EventCandidate? CommunityCenterOpening(SnapshotEnvelope snapshot, JsonElement progress,
        string map, string routeState)
    {
        // This only quotes a route to the initial scene. Neither the warp nor
        // the offer is a receipt for the event, the door, or the first note.
        const string key = "611439/j 4/t 800 1300/w sunny/a 0 54/H";
        if (routeState is not ("undecided" or "community_center_locked") ||
            !progress.TryGetProperty("lifecycle", out var state) || state.ValueKind != JsonValueKind.Object ||
            ReadString(state, "schema_version") != "community_center_lifecycle.v1" ||
            ReadString(state, "projection_status") != "complete_locked_base_1.6.15" ||
            ReadString(state, "stage") != "initial_unlock_pending" ||
            ReadBool(state, "door_unlock_received") != false || ReadBool(state, "door_unlock_pending") != false ||
            !state.TryGetProperty("initial_unlock_event", out var scene) || scene.ValueKind != JsonValueKind.Object ||
            ReadString(scene, "event_id") != "611439" || ReadString(scene, "source_asset") != "Data/Events/Town" ||
            ReadString(scene, "event_key") != key || ReadString(scene, "expected_event_key") != key ||
            ReadBool(scene, "asset_locked") != true || ReadBool(scene, "event_key_matches_locked_base") != true ||
            ReadBool(scene, "event_seen") != false || ReadBool(scene, "event_active") != false)
            return null;

        // Native j uses Stats.DaysPlayed (one-based). The calendar's total_days
        // is zero-based. Do not schedule a generic wait just to open this window.
        if (SnapshotGameClockBudgetReader.CurrentTime(snapshot) is not int clock || clock < 800 || clock > 1300 ||
            !TryReadStrictStateFieldValue(snapshot, "world_progress", "game_state_query_calendar_state", out var calendar) ||
            calendar.ValueKind != JsonValueKind.Object || ReadIntOptional(calendar, "days_played") is not (> 4) ||
            ReadIntOptional(calendar, "time_of_day") != clock ||
            !DryInTown(snapshot) ||
            !TryReadStrictStateFieldValue(snapshot, "player", "multiplayer_runtime", out var runtime) ||
            runtime.ValueKind != JsonValueKind.Object || ReadBool(runtime, "context_is_main_player") != true)
            return null;

        // If landing did not start the event, don't turn around and loop.
        if (map == "Town" && ReadStateFieldIntOptional(snapshot, "player", "tile_x") == 0 &&
            ReadStateFieldIntOptional(snapshot, "player", "tile_y") == 54) return null;
        var connectors = RouteConnectorCandidates(snapshot, int.MaxValue)
            .Where(c => c.Kind == "route_connector_tile" && c.Available && c.AllowedNow == true &&
                c.AllowedToday == true && c.BlockReasons.Length == 0).ToArray();
        // The native maximum is inclusive. Gate budgets use exclusive closing.
        var routes = FindResolvedRoutePlans(snapshot, map, "Town", connectors,
            serviceCloseExclusive: 1301, requiredLanding: (0, 54));
        var best = routes.Where(r => r.FirstConnectorCandidate is not null)
            .Select(r => r.FirstConnectorCandidate!)
            .Where(c => c.EstimatedTicks > 0 &&
                ReadParameterInt(c.Parameters, ConnectorRouteExecutionBudgetPolicy.LatestGateFinish) is int latest &&
                GameClockBudgetPolicy.ClockMinutesBetween(0, clock) +
                    GameClockBudgetPolicy.TicksToGameMinutes(c.EstimatedTicks) <= latest)
            .OrderBy(c => GameClockBudgetPolicy.TicksToGameMinutes(c.EstimatedTicks) +
                ConnectorRouteExecutionBudgetPolicy.UnpaidMinutes(c.Parameters))
            .FirstOrDefault();
        if (best is null) return null;
        return CloneCandidate(best, candidateId: "community-center-opening-route:" + map,
            availabilityClass: "community_center_opening_rolling_route",
            expectedEffect: best.ExpectedEffect + ";one_connector_then_fresh_snapshot=true",
            parameters: [.. best.Parameters,
                Parameter("continuation.option_id", "community_center.donate_bundle_items"),
                Parameter("continuation.target_location", "Town"),
                Parameter("continuation.lifecycle_stage", "initial_unlock_pending")]);
    }

    // The native "w sunny" test checks !IsRainingHere at the destination.
    // The player's current map can use a different weather context.
    private static bool DryInTown(SnapshotEnvelope snapshot) =>
        TryReadStrictStateFieldValue(snapshot, "time", "location_context_weather", out var contexts) &&
        contexts.ValueKind == JsonValueKind.Array &&
        contexts.EnumerateArray().Where(c => c.ValueKind == JsonValueKind.Object &&
            ReadString(c, "location_context_id") == "Default").Take(2).ToArray() is [var town] &&
        ReadBool(town, "is_raining") == false;
}
