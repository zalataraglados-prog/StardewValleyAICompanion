using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.OptionRegistry;

namespace StardewAI.Backend.Tests;

public sealed partial class BackendEndpointTests
{
    private static SnapshotEnvelope LeavingPrivateRoom(string scenario)
    {
        var snapshot = ScheduledContactFrame(4, 12, scenario);
        var locations = snapshot.State["locations"].Deserialize<JsonObject>()!;
        var grid = locations["collision_grid"]!["value"]!;
        // NPC is at x=12, walking toward x=7. A door at x=9 divides them.
        var split = scenario == "stillInside" ? 5 : 9;
        grid["notable_tiles"] = JsonSerializer.SerializeToNode(
            Enumerable.Range(0, (int)grid["height"]!).Select(y => new
            {
                tile_x = split, tile_y = y, collision_blocked = true, native_collision_blocked = true,
                interior_door = y == 6, friendship_door = y == 6,
                friendship_door_allowed_now = false, friendship_door_green_rain_override = false,
                action = y == 6 ? "Door Abigail" : null
            }));
        snapshot.State["locations"] = JsonSerializer.SerializeToElement(locations);
        snapshot.StateHash = SnapshotHash.ComputeStateHash(snapshot.State);
        return snapshot;
    }

    [Theory]
    [InlineData("leaving", true)]
    [InlineData("stillInside", false)]
    [InlineData("future", false)]
    [InlineData("stationary", false)]
    [InlineData("stale", false)]
    [InlineData("closing", false)]
    [InlineData("crossing", false)]
    [InlineData("alreadyWaited", false)]
    [InlineData("otherMap", false)]
    [InlineData("noOption", false)]
    public void OnlyActiveExitToReachableStandAllowsOneRecheck(string scenario, bool retry)
    {
        var frame = LeavingPrivateRoom(scenario);
        var initial = SocialCandidateBuilder.Build(frame, "social.talk_npc").Single(t => t.CandidateId == "social:talk:Abigail");
        Assert.False(initial.Available);
        Assert.Contains(SocialCandidateBuilder.FriendshipGateBlock, initial.BlockReasons);
        var binding = new OptionAvailabilityCandidate
        {
            OptionId = "social.talk_npc",
            Parameters =
            [
                new() { Name = "continuation.option_id", Value = scenario == "noOption" ? "" : "social.talk_npc" },
                new() { Name = "continuation.npc_name", Value = "Abigail" },
                new() { Name = "continuation.target_location", Value = scenario == "otherMap" ? "Town" : "SeedShop" },
                new() { Name = "continuation.retry_count", Value = scenario == "alreadyWaited" ? "1" : "" },
                new() { Name = "continuation.retry_game_time", Value = scenario == "alreadyWaited" ? "930" : "" }
            ]
        };
        var row = Assert.Single(new CandidateOptionAvailabilityEvaluator().Evaluate(frame, new[] { binding }).Options)
            .SocialCandidates.Single(t => t.CandidateId.StartsWith("social:talk:Abigail", StringComparison.Ordinal));
        Assert.Equal(retry, row.Available);
        if (!retry)
        {
            Assert.Contains(SocialCandidateBuilder.FriendshipGateBlock, row.BlockReasons);
            return;
        }
        Assert.Equal("social_continuation_retry_wait", row.Kind);
        Assert.Equal(600, row.EstimatedTicks);
        Assert.Contains(row.Parameters, p => p.Name == "continuation.retry_count" && p.Value == "1");
        Assert.Contains(row.Parameters, p => p.Name == "continuation.npc_name" && p.Value == "Abigail");
    }
}
