using System;
using StardewAI.Contracts.Execution;
using StardewAI.Core.Infrastructure;

namespace StardewAI.Core.Execution;

public static class ConnectorRouteExecutionBudgetPolicy
{
    public const string ShortestPathTilesParameter =
        "compiler_context.route_shortest_path_tiles";
    public const string RecoveryRouteStepKind = "rolling_route_home_connector";
    internal const string FollowupMinutes = "route.projected_followup_minutes";
    internal const string SocialFollowupMinutes = "social_route.projected_followup_minutes";
    internal const string SocialArrivalFloor = "social_route.earliest_arrival_minute";
    internal const string FirstClosesAt = "route.first_connector_closes_at";
    internal const string ServiceClosesAt = "shop_route.service_closes_at";
    internal const string EarliestGateFinish = "route.earliest_first_finish_minute";
    internal const string LatestGateFinish = "route.latest_first_finish_minute";

    // The older social field describes the same unpaid legs as the general
    // field. Only the first connector is executable on the current snapshot.
    internal static int UnpaidMinutes(SmallModelActionParameter[] parameters) =>
        Math.Max(0, SnapshotValueReader.ReadOrdinalParameterInt(parameters, FollowupMinutes)
            ?? SnapshotValueReader.ReadOrdinalParameterInt(parameters, SocialFollowupMinutes) ?? 0);

    // Planning runs while the world keeps moving, so a fresh native path can
    // need a short bounded detour around characters or transient occupancy.
    public const int DynamicOccupancyDetourAllowanceTiles = 16;
    public const int MaximumMovementTiles = 512;

    public static int MovementTileLimit(int transparentShortestPathTiles) =>
        Math.Max(
            1,
            Math.Min(
                MaximumMovementTiles,
                Math.Max(0, transparentShortestPathTiles) +
                DynamicOccupancyDetourAllowanceTiles));

    // Local approaches and connector approaches share a feasibility rate.
    // Only the connector owns the dynamic-occupancy allowance.
    internal const int WalkTicksPerTile = 60;

    internal static int WalkMinutes(int tiles) => tiles <= 0 ? 0 :
        GameClockBudgetPolicy.TicksToGameMinutes(checked(tiles * WalkTicksPerTile));

    public static int EstimatedTicks(int transparentShortestPathTiles) =>
        MovementTileLimit(transparentShortestPathTiles) * WalkTicksPerTile;

    // Keep a clock increment for connector transit and coarse clock rounding.
    public static int RecoveryTravelGameMinutes(int transparentShortestPathTiles) =>
        10 + GameClockBudgetPolicy.MovementTilesToGameMinutes(
            MovementTileLimit(transparentShortestPathTiles));
}
