using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;
using StardewAI.Core.Execution;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;
using StardewAI.LiveTrainingLoop;

static partial class Program
{
    private static bool SingleArrivalAction(JsonObject queue, string hash, string option, out JsonObject item)
    {
        item = null!;
        if (ReadString(queue, "status") != "pending" || ReadString(queue, "state_hash") != hash ||
            queue["items"] is not JsonArray { Count: 1 } items || items[0] is not JsonObject first ||
            ReadString(first, "option_id") != option || ReadString(first, "status") != "pending" ||
            first["normalized_command"] is not JsonObject command || ReadString(command, "state_hash") != hash ||
            ReadString(command, "option_id") != option) return false;
        item = first;
        return true;
    }

    // Do not rank a fresh day here. Only the owned, one-shot gift has a
    // local terminal action, an exact receipt and no follow-up trip.
    private static async Task<(JsonObject Response, JsonObject Plan, JsonObject Queue, JsonObject Ranking)?>
        ReviewHomeArrivalAsync(HttpClient http, LiveTrainingOptions options, string hash, JsonObject current)
    {
        const string option = "rewards.claim_starter_gift";
        var state = current["state"];
        var location = state?["current_location"];
        var home = location?["home_context"]?["value"];
        var map = (string?)home?["home_location_id"];
        if (ReadString(current, "state_hash") != hash ||
            (string?)location?["starter_gift_claim"]?["status"] != "available" ||
            location?["starter_gift_claim"]?["value"] is not JsonObject gift ||
            (string?)gift["status"] != "ready" || (string?)gift["location_id"] != map ||
            (bool?)gift["farmhouse_owned_by_current_player"] != true || (bool?)gift["is_farmhouse"] != true ||
            (bool?)gift["exact_starter_gift_present"] != true || (bool?)gift["inventory_accepts_all_outputs"] != true ||
            (bool?)gift["expected_quest_present_before"] != false ||
            (string?)gift["projection_fingerprint"] is not { Length: > 0 } fingerprint ||
            (string?)state?["menus"]?["active_menu"]?["status"] != "available" ||
            (bool?)state?["menus"]?["active_menu"]?["value"]?["is_open"] != false ||
            (string?)state?["locations"]?["collision_grid"]?["status"] != "available" ||
            (string?)state?["locations"]?["collision_grid"]?["value"]?["location_id"] != map ||
            home?["bed_tile_x"] is not JsonValue bx || !bx.TryGetValue<int>(out var bedX) ||
            home["bed_tile_y"] is not JsonValue by || !by.TryGetValue<int>(out var bedY)) return null;

        var snapshot = current.Deserialize<SnapshotEnvelope>(JsonOptions);
        if (snapshot is null || !SnapshotHash.MatchesStateHash(snapshot.State, hash) ||
            DailyPlanResourceBudget.JointEnergyBudget(snapshot) is not > 0 ||
            SnapshotGameClockBudgetReader.CurrentTime(snapshot) is not int clock || clock != ReadInGameTime(current) ||
            CandidateOptionAvailabilityEvaluator.RequiresExclusiveRecovery(snapshot, planDayClose: true)) return null;

        var work = await BuildQueueFromDailyPlanExcludingDirectionsAsync(http, options, hash, [],
            [option], [], candidateKindOverride: "claim_starter_gift", maxCandidatesOverride: 1, homeArrivalReview: true);
        if (!SingleArrivalAction(work.Queue, hash, option, out var item) ||
            ReadQueueParameterString(item, "projection_fingerprint") != fingerprint ||
            ReadQueueParameterString(item, "target_location") != map ||
            !int.TryParse(ReadQueueParameterString(item, "stand_tile_x"), out var x) ||
            !int.TryParse(ReadQueueParameterString(item, "stand_tile_y"), out var y) ||
            NativeSleepTargetProjection.SelectApproachTile(snapshot, bedX, bedY, (x, y)) is null ||
            !PlannedDispatchFits(item, clock, recovery: false) ||
            !int.TryParse(ReadQueueParameterString(item, PlannedDayClose.ReserveParameter), out var reserve) || reserve <= 0 ||
            work.Plan["steps"] is not JsonArray { Count: 1 } steps ||
            (int?)steps[0]?["estimated_minutes"] is not > 0 ||
            (int)steps[0]!["estimated_minutes"]! + reserve > GameClockBudgetPolicy.ClockMinutesBetween(clock, 2400))
            return null;

        work.Ranking["home_arrival_review"] = new JsonObject { ["resume_native_save"] = true };
        return work;
    }
}
