using System;

namespace StardewAI.Core.Execution;

internal static class CollectionApproachBudget
{
    internal const string Tiles = "budget.collection_route_tiles";

    // Native collection walks and interacts in one action. Round once, even
    // when successive targets share a stand and only the interaction remains.
    internal static int Ticks(int distance, bool harvest) =>
        checked(Math.Max(0, distance) * ConnectorRouteExecutionBudgetPolicy.WalkTicksPerTile +
            (harvest ? CropHarvestBudgetPolicy.HarvestTicksPerCrop : 30));
}
