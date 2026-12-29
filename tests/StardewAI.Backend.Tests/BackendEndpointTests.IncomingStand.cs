using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;
using StardewAI.Core.OptionRegistry;

namespace StardewAI.Backend.Tests;

public sealed partial class BackendEndpointTests
{
    [Theory]
    [InlineData("incoming", 12, 7)]
    [InlineData("left", 12, 7)]
    [InlineData("from-north", 13, 6)]
    [InlineData("stale", 13, 6)]
    [InlineData("idle", 13, 6)]
    [InlineData("stationary", 13, 6)]
    [InlineData("opposite-facing", 13, 6)]
    [InlineData("missing-facing", 13, 6)]
    [InlineData("future", 13, 6)]
    [InlineData("wrong-map", 13, 6)]
    [InlineData("not-adjacent", 13, 6)]
    [InlineData("wrong-key", 13, 6)]
    [InlineData("shortest", 13, 6)]
    [InlineData("wall", 13, 6)]
    public void PreferAnEqualWalkThatLeavesTheIncomingVillagerRoom(string scenario, int x, int y)
    {
        var before = ScheduledContactFrame(scenario == "left" ? 10 : 14, 12, scenario);
        var player = before.State["player"].Deserialize<JsonObject>()!;
        player["tile_y"]!["value"] = scenario == "shortest" ? 6 : 8;
        before.State["player"] = JsonSerializer.SerializeToElement(player);
        var npcs = before.State["npcs"].Deserialize<JsonObject>()!;
        var person = npcs["social_interaction"]!["value"]![0]!;
        person["tile_y"] = 6;
        person["facing_direction"] = scenario switch
        {
            "left" or "opposite-facing" => 3, "from-north" => 2, _ => 1
        };
        if (scenario == "missing-facing") person.AsObject().Remove("facing_direction");
        if (scenario == "wrong-key") person["schedule_key"] = "changed";
        var entries = npcs["schedules"]!["value"]![0]!["entries"]!.AsArray();
        entries.RemoveAt(0);
        var leg = entries[0]!;
        leg["target_tile_x"] = scenario switch
        {
            "left" => 11, "not-adjacent" => 14, "from-north" => 12, _ => 13
        };
        leg["target_tile_y"] = scenario == "from-north" ? 7 : 6;
        leg["target_location_name"] = scenario == "wrong-map" ? "Town" : "SeedShop";
        leg["route_count"] = 1;
        leg["adjacent_route_pixel_distance"] = 0;
        before.State["npcs"] = JsonSerializer.SerializeToElement(npcs);
        if (scenario == "wall")
        {
            var locations = before.State["locations"].Deserialize<JsonObject>()!;
            locations["collision_grid"]!["value"]!["notable_tiles"] = JsonSerializer.SerializeToNode(
                new[] { new { tile_x = 12, tile_y = 7, collision_blocked = true } });
            before.State["locations"] = JsonSerializer.SerializeToElement(locations);
        }
        before.StateHash = SnapshotHash.ComputeStateHash(before.State);
        var talk = Assert.Single(SocialCandidateBuilder.Build(before, "social.talk_npc"),
            row => row.CandidateId == "social:talk:Abigail");
        Assert.True(talk.Available, string.Join(",", talk.BlockReasons));
        Assert.Equal(x, talk.TileX);
        Assert.Equal(y, talk.TileY);
        Assert.Equal("12", Assert.Single(talk.Parameters, p => p.Name == "npc_tile_x").Value);
        Assert.Equal("6", Assert.Single(talk.Parameters, p => p.Name == "npc_tile_y").Value);
        Assert.Equal(scenario == "shortest" ? "1" : "3",
            Assert.Single(talk.Parameters, p => p.Name == "route_distance_tiles").Value);
    }
}
