using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;

namespace StardewAI.GoalConditionedBootstrap;

internal static partial class CropSeedResourceBoundary
{
    internal static void VerifyObservedWateringResources(SnapshotEnvelope before, SnapshotEnvelope after,
        string location, MoneyRevenueCropPlantingTile tile, bool applied, NativePickupInventorySummary pickup)
        => VerifyObservedWateringWithPickup(before, after, location, tile, applied, _ => pickup);

    internal static NativePickupInventorySummary VerifyObservedWateringWithPickup(SnapshotEnvelope before, SnapshotEnvelope after,
        string location, MoneyRevenueCropPlantingTile tile, bool applied, Func<int, NativePickupInventorySummary> readPickup)
    {
        Require(FullShipmentRecoverySettlementBoundaryProjector.TryProject(before, out _) &&
                FullShipmentRecoverySettlementBoundaryProjector.TryProject(after, out _),
            "Observed crop watering lacks the original readable persistent resource boundary.");
        var comparison = ProjectVerifiedWatering(before, after, location, tile, applied);
        var pickup = readPickup(Int(Value(Field(after, "player", "watering_can_state")!), "water_left"));
        if (pickup.ReceiveCounters is { Count: > 0 } counters)
            VerifyWateringPickupCounters(before, comparison, counters);
        // Slots, stock graph and derived mirrors still consume the raw frames.
        // Only the final invariant uses the independently checked watering view.
        VerifyObservedPickupCore(before, after, pickup, comparison);
        return pickup;
    }

    private static void VerifyWateringPickupCounters(SnapshotEnvelope before, SnapshotEnvelope comparison,
        IReadOnlyDictionary<string, uint> counters)
    {
        const string field = "game_state_query_unlock_state";
        var actor = NativeExecutionSourceSupport.Identity(before.PlayerId);
        Require(before.GameVersion == "1.6.15" && comparison.GameVersion == before.GameVersion &&
                NativeExecutionSourceSupport.Identity(comparison.PlayerId) == actor,
            "Watering pickup changed the native counter version or actor.");
        var expected = Field(before, "world_progress", field)!;
        var context = Value(expected);
        var players = Array(context["players"], "watering pickup statistic players");
        var player = Unique(players, "player_id", actor);
        Require(context["current_player_id"]?.GetValue<string>() == actor && player["stats"] is JsonObject &&
                players.All(row => row is JsonObject && row["is_current"] is JsonValue flag &&
                    flag.TryGetValue<bool>(out var current) && current == ReferenceEquals(row, player)),
            "Watering pickup lacks a unique current actor statistic baseline.");
        var stats = player["stats"]!.AsObject();
        foreach (var (name, delta) in counters)
        {
            uint prior = 0;
            Require((!stats.TryGetPropertyValue(name, out var raw) || raw is JsonValue number && number.TryGetValue(out prior)) &&
                    prior <= uint.MaxValue - delta, "Watering pickup has an invalid statistic baseline.");
            stats[name] = prior + delta;
        }
        EqualExpectedResourceField("world_progress", field, expected, Field(comparison, "world_progress", field), "Watering pickup");

        // Only the private water comparison is normalized. The receipt and raw stock frames stay intact.
        var world = JsonNode.Parse(comparison.State["world_progress"].GetRawText())!.AsObject();
        world[field] = Field(before, "world_progress", field);
        comparison.State["world_progress"] = JsonSerializer.SerializeToElement(world, JsonDefaults.Options);
    }
}
