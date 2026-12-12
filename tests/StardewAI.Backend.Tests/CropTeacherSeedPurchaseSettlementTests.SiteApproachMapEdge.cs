using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;

namespace StardewAI.Backend.Tests;

public sealed partial class CropTeacherSeedPurchaseSettlementTests
{
    [Theory]
    [InlineData(3, 3)]
    [InlineData(4, 2)]
    [InlineData(3, 2)]
    public void OriginalSiteProjectionMayIncludeAnUnusableAdjacentMapEdge(int width, int height)
    {
        var f = MapEdgeSiteFixture(width, height); using var host = f.Runtime;
        var path = MapEdgeSiteObservation(f, width, height);
        var original = File.ReadAllBytes(path);
        var scope = OpenSiteObservation(f, path);
        Assert.NotNull(scope.Target);
        Assert.InRange(scope.Target!.TileX, 0, width - 1);
        Assert.InRange(scope.Target.TileY, 0, height - 1);
        Assert.False(scope.NativeOutcomeVerified);
        Assert.False(scope.ResourceBoundaryVerified);
        Assert.Equal(original, File.ReadAllBytes(path));
    }

    [Theory]
    [InlineData("walkable")]
    [InlineData("approachable")]
    [InlineData("on_map")]
    [InlineData("status")]
    [InlineData("missing_marker")]
    [InlineData("oversized")]
    [InlineData("outside_layout")]
    public void MapEdgeObservationDoesNotAdmitOutsideActionsOrUnprovenPadding(string fault)
    {
        var width = fault == "outside_layout" ? 1 : 3;
        var f = MapEdgeSiteFixture(width, 3); using var host = f.Runtime;
        var path = MapEdgeSiteObservation(f, width, 3);
        var observed = JsonSerializer.Deserialize<SnapshotEnvelope>(File.ReadAllText(path), JsonOptions)!;
        ChangeState(observed, "current_location", location =>
        {
            var context = location["site_preparation_context"]!["value"]!;
            if (fault == "outside_layout")
            {
                var rows = context["tiles"]!.AsArray();
                foreach (var row in rows.Where(row => row!["tile_x"]!.GetValue<int>() > width).ToArray()) rows.Remove(row);
                context["bounds"]!["max_x"] = width;
                context["tile_count"] = rows.Count;
            }
            var outside = context["tiles"]!.AsArray().First(row => row!["tile_x"]!.GetValue<int>() >= width)!.AsObject();
            switch (fault)
            {
                case "walkable": outside["map_passable"] = true; break;
                case "approachable": outside["watering_refill_approach_standable"] = true; break;
                case "on_map": outside["on_map"] = true; break;
                case "status": outside["status"] = "ready_to_till"; break;
                case "missing_marker": outside.Remove("on_map"); break;
                case "oversized": context["bounds"]!["max_x"] = width + 1; break;
            }
        });
        Fixture.Save(path, observed);
        Assert.Throws<InvalidDataException>(() => OpenSiteObservation(f, path));
        Assert.Equal(0, f.Runtime.Handler.Commits);
    }

    private static OwnedRouteFixture MapEdgeSiteFixture(int width, int height) => new(prepareSource: source =>
    {
        ChangeState(source.Before, "player", player =>
        { player["tile_x"]!["value"] = width - 1; player["tile_y"]!["value"] = height - 1; });
        ChangeState(source.Before, "current_location", location =>
        {
            location["map"]!["value"]!["id"] = "";
            location["map"]!["value"]!["width"] = width;
            location["map"]!["value"]!["height"] = height;
        });
    });

    private static string MapEdgeSiteObservation(OwnedRouteFixture f, int width, int height)
    {
        var path = WriteSiteObservation(f, width, height);
        var observed = JsonSerializer.Deserialize<SnapshotEnvelope>(File.ReadAllText(path), JsonOptions)!;
        ChangeState(observed, "current_location", location =>
        {
            foreach (var row in location["site_preparation_context"]!["value"]!["tiles"]!.AsArray().OfType<JsonObject>())
            {
                var outside = row["tile_x"]!.GetValue<int>() >= width || row["tile_y"]!.GetValue<int>() >= height;
                if (!outside) continue;
                row["on_map"] = false; row["status"] = "blocked_outside_map";
                row["map_passable"] = false; row["native_blocked_without_characters"] = false;
                row["watering_refill_approach_standable"] = false;
            }
        });
        Fixture.Save(path, observed);
        return path;
    }
}
