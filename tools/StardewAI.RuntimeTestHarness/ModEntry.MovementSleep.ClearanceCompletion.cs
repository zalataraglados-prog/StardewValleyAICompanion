using StardewAI.RuntimePrimitives;
using StardewValley.TerrainFeatures;
using StardewValley.Tools;

namespace StardewAI.RuntimeTestHarness;

public sealed partial class ModEntry
{
    private static bool ClearObstacleTargetCompleted(ActiveClearObstacle active)
    {
        if (active.TargetIsTreeMoss) return TreeMossHarvestCompleted(active);
        if (active.WildTreeChop is not null) return WildTreeChopCompleted(active);
        var tile = active.Target.ToVector2();
        var objectPresent = active.Location.objects.ContainsKey(tile);
        if (active.TargetIsArtifactSpot) return !objectPresent;
        if (ObstacleLabel(active.Location, active.Target) == "clear") return true;
        if (!active.TargetWasWeeds || active.Tool is not Hoe || objectPresent) return false;
        var unplantedDirt = active.Location.terrainFeatures.TryGetValue(tile, out var feature) &&
            feature is HoeDirt dirt && dirt.crop is null;
        if (!unplantedDirt) return false;
        var bounds = TileRectangle(active.Target);
        var otherBlocker = active.Location.largeTerrainFeatures.Any(row => row.getBoundingBox().Intersects(bounds)) ||
            active.Location.resourceClumps.Any(row => row.getBoundingBox().Intersects(bounds));
        return NativeWeedClearanceCompletion.CanRetainHoeDirt(active.TargetWasWeeds, active.Tool is Hoe,
            objectPresent, unplantedDirt, otherBlocker);
    }
}
