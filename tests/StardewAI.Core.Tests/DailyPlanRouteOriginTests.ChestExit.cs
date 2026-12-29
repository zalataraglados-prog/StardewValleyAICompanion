using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Core.Infrastructure;

namespace StardewAI.Core.Tests;

public sealed partial class DailyPlanRouteOriginTests
{
    [Theory]
    [InlineData("right", 24, 1, 23, 1)]
    [InlineData("left", -1, 1, 0, 1)]
    [InlineData("top", 9, -1, 9, 0)]
    [InlineData("bottom", 9, 4, 9, 3)]
    [InlineData("corner", 24, 4, -1, -1)]
    [InlineData("far", 25, 1, -1, -1)]
    [InlineData("door", 24, 1, -1, -1)]
    [InlineData("inside", 23, 1, -1, -1)]
    public void StorageExitUsesOnlyAnAdjacentMapEdgeWarp(string test, int x, int y, int sx, int sy)
    {
        var result = StoragePlacementLayoutProjection.BoundaryApproach(
            test == "door" ? "building_door" : "warp", x, y, 24, 4);
        Assert.Equal((sx, sy), (result?.X ?? -1, result?.Y ?? -1));
    }

    [Theory]
    [InlineData("adjacent", 8)]
    [InlineData("unknown", 11)]
    [InlineData("unresolved", 11)]
    [InlineData("far", 11)]
    [InlineData("no_other_tile", 11)]
    [InlineData("blocked", 11)]
    public void FirstChestPrefersNearbyTileThatKeepsTheExitShort(string test, int target)
    {
        var snapshot = World(startX: 10);
        var maps = JsonSerializer.SerializeToNode(snapshot.State["locations"])!;
        var routes = maps["route_connectors"]!;
        if (test == "unknown") routes["status"] = "unavailable";
        var edge = routes["value"]!["connectors"]![0]!;
        edge["tile_x"] = 24;
        edge["resolved"] = test != "unresolved";
        edge.AsObject().Remove("stand_tile_x");
        edge.AsObject().Remove("stand_tile_y");
        if (test == "blocked")
            maps["collision_grid"]!["value"]!["notable_tiles"]!.AsArray().Add(new JsonObject
            {
                ["tile_x"] = 8, ["tile_y"] = 1, ["collision_blocked"] = true
            });
        snapshot.State["locations"] = JsonSerializer.SerializeToElement(maps);
        snapshot.State["current_location"] = JsonSerializer.SerializeToElement(new
        {
            chests = new { status = "available", value = new { schema_version = "storage_infrastructure.v1",
                status = "available", scope_location_id = "Farm", access_points = Array.Empty<object>() } }
        });
        int other = test == "far" ? 7 : 8;
        var legal = JsonSerializer.SerializeToElement(new
        {
            location_id = "Farm", placement_probe_status = "native_legal_tiles_available",
            static_legal_tile_ranges = new[] { new { y = 1, start_x = 11, end_x = 11 },
                new { y = 1, start_x = other, end_x = other } }.Take(test == "no_other_tile" ? 1 : 2)
        });
        var layout = new StoragePlacementLayoutProjection().SelectCurrentMapTile(snapshot, legal);
        Assert.Equal("available", layout.Status);
        Assert.Equal(target, layout.TargetTileX);
        Assert.Equal(target == 8 ? 1 : 0, layout.RouteDistanceTiles);
        Assert.Equal(layout.BaselineReachableTileCount - 1, layout.ReachableTileCountAfterPlacement);
    }
}
