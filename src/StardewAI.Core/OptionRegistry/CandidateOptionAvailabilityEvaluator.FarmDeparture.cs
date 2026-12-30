using System;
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
    // Farm crops establish a reason to go outside, never a remotely executable
    // harvest. Only the current map has an authoritative walkability grid.
    public (string Farm, string Candidate, int WorkMinutes)? HomeHarvestDeparture(SnapshotEnvelope snapshot)
    {
        var here = ReadStateFieldString(snapshot, "player", "location_id");
        if (string.IsNullOrWhiteSpace(here) || !ReadableStatus(ReadStateFieldStatus(snapshot, "player", "location_id")) ||
            !ReadableStatus(ReadStateFieldStatus(snapshot, "current_location", "home_context")) ||
            ReadStateFieldValue(snapshot, "current_location", "home_context") is not { ValueKind: JsonValueKind.Object } home ||
            ReadString(home, "home_location_id") != here || ReadString(home, "current_location_id") != here ||
            ReadBool(home, "home_available") != true || ReadBool(home, "current_location_is_home") != true ||
            !ReadableStatus(ReadStateFieldStatus(snapshot, "farm", "farm_identity")) ||
            ReadStateFieldValue(snapshot, "farm", "farm_identity") is not { ValueKind: JsonValueKind.Object } identity ||
            ReadBool(identity, "is_farm") != true || ReadString(identity, "location_id") is not { Length: > 0 } farm ||
            farm == here || DailyPlanResourceBudget.KnownEmptySlots(snapshot) is not > 0 ||
            !ReadableStatus(ReadStateFieldStatus(snapshot, "farm", "crops")) ||
            ReadStateFieldValue(snapshot, "farm", "crops") is not { ValueKind: JsonValueKind.Array } crops ||
            !ReadableStatus(ReadStateFieldStatus(snapshot, "locations", "route_connectors")) ||
            ReadStateFieldValue(snapshot, "locations", "route_connectors") is not { ValueKind: JsonValueKind.Object } exits ||
            ReadString(exits, "location_id") != here ||
            !ReadableStatus(ReadStateFieldStatus(snapshot, "locations", "collision_grid")) ||
            PlanTileProjection.RouteGrid(snapshot) is not { } grid || ReadString(grid, "location_id") != here)
            return null;

        var ready = crops.EnumerateArray().Where(c => c.ValueKind == JsonValueKind.Object &&
            ReadString(c, "location_id") == farm && ReadBool(c, "dead") == false &&
            ReadBool(c, "ready_for_harvest") == true && ReadBool(c, "is_garden_pot") == false &&
            ReadString(c, "harvest_method") == "Grab" && ReadBool(c, "forage_crop") == false &&
            ReadString(c, "harvest_item_projection_status") == "exact_from_live_index_of_harvest" &&
            ReadBool(c, "harvest_outcome_resolved") == true && ReadString(c, "harvest_item_id") is { Length: > 0 } id &&
            ReadString(c, "harvest_item_qualified_id") == "(O)" + id &&
            ActionQueueCompiler.InventoryMayAcceptHarvestYield(snapshot, c)).ToArray();
        if (ready.Length == 0) return null;

        foreach (var trip in RouteConnectorCandidates(snapshot, int.MaxValue).OrderBy(c => c.EstimatedTicks))
        {
            if (trip.Kind != "route_connector_tile" || trip.LocationId != here || !trip.Available ||
                trip.AllowedNow != true || trip.AllowedToday != true || trip.BlockReasons.Length != 0 ||
                ReadParameter(trip.Parameters, "expected_target_location") != farm ||
                ReadParameterInt(trip.Parameters, "expected_arrival_tile_x") is not int x ||
                ReadParameterInt(trip.Parameters, "expected_arrival_tile_y") is not int y || x < 0 || y < 0 ||
                ActionQueueCompiler.HomewardMinutes(snapshot, farm, x, y, out _) is null) continue;

            // The landing-to-crop estimate is a lower bound, not a path proof.
            // The compiled connector reserves the return; reprice on arrival.
            var distance = ready.Where(c => ReadNullableInt(c, "tile_x") is >= 0 && ReadNullableInt(c, "tile_y") is >= 0)
                .Select(c => Math.Abs((long)ReadInt(c, "tile_x") - x) + Math.Abs((long)ReadInt(c, "tile_y") - y))
                .DefaultIfEmpty(long.MaxValue).Min();
            if (distance > ConnectorRouteExecutionBudgetPolicy.MaximumMovementTiles) continue;
            var minutes = GameClockBudgetPolicy.TicksToGameMinutes(CollectionApproachBudget.Ticks((int)distance, harvest: true))
                + ConnectorRouteExecutionBudgetPolicy.WalkMinutes((int)distance);
            return (farm, trip.CandidateId, minutes);
        }
        return null;
    }
}
