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
        var copper = counters.GetValueOrDefault("copperFound") > 0;
        var stone = counters.GetValueOrDefault("stoneGathered") > 0 && stats["stoneGathered"]!.GetValue<uint>() >= 100;
        if (copper || stone) VerifyWateringReceiveMail(before, comparison, player, copper, stone);
        EqualExpectedResourceField("world_progress", field, expected, Field(comparison, "world_progress", field), "Watering pickup");

        // Only the private water comparison is normalized. The receipt and raw stock frames stay intact.
        var world = JsonNode.Parse(comparison.State["world_progress"].GetRawText())!.AsObject();
        world[field] = Field(before, "world_progress", field);
        comparison.State["world_progress"] = JsonSerializer.SerializeToElement(world, JsonDefaults.Options);
    }

    // OnItemReceived uses hasOrWillReceiveMail for the receiving farmer only.
    private static void VerifyWateringReceiveMail(SnapshotEnvelope before, SnapshotEnvelope comparison,
        JsonObject player, bool copper, bool stone)
    {
        const string tomorrow = "mail_for_tomorrow";
        const string silent = "%&NL&%";
        // Older counter-only views cannot justify any mail delta. Leave both
        // original comparisons intact when no mail evidence was projected.
        if (!player.ContainsKey(tomorrow) && !player.ContainsKey("mailbox") && !player.ContainsKey("mail_received"))
            return;
        static string[] Flags(JsonNode? value) => Array(value, "watering mail").Select(entry =>
            entry is JsonValue flag && flag.TryGetValue<string>(out var id) && id is not null
                ? id : throw new InvalidDataException("Watering pickup mail flag is invalid.")).ToArray();

        bool SameFlags(string[] flags, JsonObject view) =>
            Flags(Value(view)).Order(StringComparer.Ordinal).SequenceEqual(flags.Order(StringComparer.Ordinal));
        var known = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in new[] { "mail_received", "mailbox" })
        {
            var flags = Flags(player[field]);
            var view = Field(before, "quests", field, required: false);
            Require(view is null || SameFlags(flags, view), "Watering pickup has inconsistent mail history.");
            known.UnionWith(flags);
        }
        var prior = Flags(player[tomorrow]);
        var scheduled = prior.ToHashSet(StringComparer.Ordinal);
        Require(scheduled.Count == prior.Length, "Watering pickup tomorrow mail baseline is duplicated.");
        void Schedule(string flag, bool noLetter)
        {
            if (!known.Contains(flag) && !scheduled.Contains(flag) && !scheduled.Contains(flag + silent))
                scheduled.Add(noLetter ? flag + silent : flag);
        }
        if (stone) Schedule("robinWell", false);
        if (copper) Schedule("copperFound", true);
        player[tomorrow] = new JsonArray(scheduled.Order(StringComparer.Ordinal).Select(id => (JsonNode)id).ToArray());

        // The quest adapter uses default string ordering, unlike the ordinal
        // unlock projection. Verify the exact multiset independently of locale.
        var mirror = Field(before, "quests", tomorrow, required: false);
        var observed = Field(comparison, "quests", tomorrow, required: false);
        if (mirror is null && observed is null) return;
        Require(Readable(mirror) && Readable(observed) && SameFlags(prior, mirror!) && SameFlags(scheduled.ToArray(), observed!) &&
            Flags(Value(observed!)).Where(flag => prior.Contains(flag)).SequenceEqual(Flags(Value(mirror!))),
            "Watering pickup tomorrow mail mirror differs from the current farmer.");
        if (scheduled.Count == prior.Length) return;
        observed!["value"] = Value(mirror!).DeepClone();
        EqualExpectedResourceField("quests", tomorrow, mirror, observed, "Watering pickup");
        var quests = JsonNode.Parse(comparison.State["quests"].GetRawText())!.AsObject();
        quests[tomorrow] = mirror;
        comparison.State["quests"] = JsonSerializer.SerializeToElement(quests, JsonDefaults.Options);
    }
}
