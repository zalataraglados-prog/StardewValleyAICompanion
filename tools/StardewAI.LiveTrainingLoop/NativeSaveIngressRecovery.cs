using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;
using StardewAI.Core.Infrastructure;

namespace StardewAI.LiveTrainingLoop;

public sealed class NativeSaveIngressRecovery
{
    private string day = string.Empty;
    private bool arrivalOffered;
    private bool harvestDepartureOffered;
    private bool legReviewed;
    private ((string Map, int X, int Y) Tile, string Save, string Player)? placedChest;
    private string? storageReturnMap;
    private readonly HashSet<(string Id, string? Evidence)> offered = new();
    private (string Hash, string Id, string Terminal)? outstanding;
    private readonly Dictionary<(string Owner, int Index), string> emptiedSlots = new();
    private ((string Owner, int Index) Slot, string After)? justEmptied;
    private (QueueReplanFilter.Deposit Stack, bool Walking)? deposit;
    private QueueReplanFilter.Deposit? reprice;
    private string? nextFrame;
    private string? workEvidence;
    private (string Map, int X, int Y)? placement;
    private (string Home, string Save, string Player)? arrival;
    public const string NoWorkReason = "no_feasible_goal_or_productive_work_before_return";

    public NativeSaveIngressDetour? Detour { get; private set; }

    public void Refresh(string currentDay, string location)
    {
        if (day != currentDay)
        {
            arrival = null;
            arrivalOffered = false;
            harvestDepartureOffered = false;
            legReviewed = false;
            offered.Clear();
            emptiedSlots.Clear();
            justEmptied = null;
            deposit = null;
            reprice = null;
            outstanding = null;
            nextFrame = null;
            placement = null;
            workEvidence = null;
            placedChest = null;
            storageReturnMap = null;
        }
        if (storageReturnMap != location) storageReturnMap = null;
        if (currentDay != day || string.Equals(location, Detour?.Waypoint, StringComparison.OrdinalIgnoreCase))
        {
            day = currentDay;
            Detour = null;
        }
    }

    internal bool TakeHarvestDeparture(string currentDay)
    {
        if (string.IsNullOrWhiteSpace(currentDay) || day != currentDay || harvestDepartureOffered) return false;
        harvestDepartureOffered = true;
        return true;
    }

    public void Observe(string currentDay, JsonObject ranking, JsonObject queue, JsonObject? autonomousDeparture = null)
    {
        if (string.IsNullOrWhiteSpace(currentDay) || (string?)queue["status"] != "pending" ||
            queue["items"] is not JsonArray { Count: 1 } items ||
            items[0] is not JsonObject item || (string?)item["option_id"] != "executor.traverse_connector" ||
            ranking["ranked_event_candidates"] is not JsonArray { Count: 1 } candidates ||
            candidates[0] is not JsonObject candidate ||
            (string?)candidate["option_id"] != "recovery.stabilize_day" ||
            (string?)candidate["candidate_id"] != "recovery:native_save_boundary" ||
            candidate["parameters"] is not JsonArray parameters)
            return;

        if (!arrivalOffered && autonomousDeparture is not null && currentDay == day &&
            (string?)queue["state_hash"] is { Length: > 0 } hash && hash == (string?)autonomousDeparture["state_hash"] &&
            (string?)ranking["global_primary_budget_recovery"]?["reason"] == NoWorkReason &&
            QueueReplanFilter.SnapshotDayKey(autonomousDeparture) == day &&
            Owner(autonomousDeparture) is { } owner &&
            Field(autonomousDeparture["state"]?["current_location"], "home_context") is JsonObject home &&
            (bool?)home["home_available"] == true && (bool?)home["current_location_is_home"] == false &&
            (string?)home["home_location_id"] is { Length: > 0 } target &&
            (string?)Field(autonomousDeparture["state"]?["player"], "location_id") is { Length: > 0 } departureMap &&
            departureMap != target && (string?)home["current_location_id"] == departureMap)
        {
            arrival = (target, owner.Save, owner.Player);
            arrivalOffered = true;
        }

        string? Value(string name) => parameters.OfType<JsonObject>()
            .Where(row => (string?)row["name"] == name)
            .Select(row => (string?)row["value"])
            .FirstOrDefault();

        var origin = Value(NativeSaveIngressDetour.OriginParameter);
        var waypoint = Value(NativeSaveIngressDetour.WaypointParameter);
        if (string.IsNullOrWhiteSpace(origin) || string.IsNullOrWhiteSpace(waypoint) ||
            string.Equals(origin, waypoint, StringComparison.OrdinalIgnoreCase))
            return;

        day = currentDay;
        Detour = new NativeSaveIngressDetour(origin, waypoint);
    }

    private static JsonNode? Field(JsonNode? source, string name) =>
        (string?)source?[name]?["status"] == "available" ? source[name]!["value"] : null;

    private static (string Save, string Player)? Owner(JsonObject snapshot) =>
        (string?)Field(snapshot, "save_id") is { Length: > 0 } save &&
        (string?)Field(snapshot, "player_id") is { Length: > 0 } player ? (save, player) : null;

    // TakeHomeArrival just verified actor, day and destination. A failed attempt,
    // refusal or identical frame can never postpone the original trip twice.
    internal bool TakeLastLegReview(string hash, string destination, JsonObject? current)
    {
        if (arrival is not { } pending || pending.Home != destination || string.IsNullOrEmpty(hash)) return false;
        var fresh = !legReviewed || nextFrame == hash ||
            nextFrame is { Length: > 0 } after && workEvidence is not null &&
            current?.Deserialize<SnapshotEnvelope>() is { State: not null } live &&
            live.StateHash == hash && SameWorkFrame(after, workEvidence, live);
        workEvidence = null;
        legReviewed = true;
        nextFrame = null;
        outstanding = null;
        deposit = null;
        if (!fresh) reprice = null;
        return fresh;
    }

    internal bool BindReviewedWork(string hash, string id, string terminal, (string Map, int X, int Y)? chest,
        JsonArray actions)
    {
        // ReviewLastLegAsync already checked the current calendar, reservations,
        // full inventory and return cost. Never allow a second approach or another job.
        var previous = reprice;
        reprice = null;
        var put = actions switch
        {
            [JsonObject single] => single,
            [JsonObject walk, JsonObject last] when
                QueueReplanFilter.IsBoundApproach(walk, last, id, "inventory.transfer_item") => last,
            _ => null
        };
        var current = terminal == "executor.transfer_material" && put is not null
            ? QueueReplanFilter.ReadDeposit(put, id, hash) : null;
        if (previous is not null && (actions.Count != 1 || !previous.GrewTo(current))) return false;

        // A partial pickup can retain its index. A deposit ID can recur only after
        // a proven empty slot and further work. All other jobs stay single-use.
        var evidence = terminal == "executor.pickup_debris" ? hash :
            current is null ? null : emptiedSlots.GetValueOrDefault(current.Slot);
        if (string.IsNullOrWhiteSpace(id) || current is not null && offered.Contains((id, hash)) ||
            !offered.Add((id, evidence))) return false;
        if (current is not null) offered.Add((id, hash));
        deposit = current is null ? null : (current, actions.Count == 2);
        placement = chest;
        workEvidence = null;
        outstanding = (hash, id, terminal);
        return true;
    }

    public void ObserveLocalWork(JsonObject receipt, string? recordedAfterPath = null)
    {
        if (outstanding is not { } pending) return;
        outstanding = null;
        var bound = deposit;
        var walked = bound is { Walking: true } walk ? walk.Stack : null;
        deposit = null;
        if ((string?)receipt["source_state_hash"] != pending.Hash || (string?)receipt["selected_candidate_id"] != pending.Id ||
            (bool?)receipt["queue_progress_verified"] != true || (bool?)receipt["after_snapshot_fresh"] != true ||
            receipt["objective_continuation"] is not null || !QueueReplanFilter.IsTrainingVerifiedExecution(receipt) ||
            (string?)receipt["after_state_hash"] is not { Length: > 0 } after || after == pending.Hash) return;
        if (receipt["step_results"] is not JsonArray { Count: > 0 } steps) return;
        var completed = (bool?)receipt["selected_queue_decision_complete"] == true &&
            (bool?)receipt["selected_candidate_completed"] == true &&
            (string?)receipt["option_id"] == pending.Terminal &&
            (bool?)steps[^1]?["selected_queue_candidate_completed"] == true &&
            (string?)steps[^1]?["option_id"] == pending.Terminal;
        if (!completed && (walked is null || pending.Terminal != "executor.transfer_material" ||
            steps is not [JsonObject move] || !NeedsDepositReview(receipt, move, after))) return;
        var state = pending.Hash;
        foreach (var node in steps)
        {
            if (node is not JsonObject step || !QueueReplanFilter.IsTrainingVerifiedExecution(step) ||
                (bool?)step["after_snapshot_fresh"] != true || (string?)step["before_state_hash"] != state ||
                EffectiveDecisionArtifactTracker.ReadCandidateId(step) != pending.Id ||
                (string?)step["after_state_hash"] is not { Length: > 0 } next) return;
            state = next;
        }
        if (state != after) return;
        if (completed)
        {
            // An approach, a hash change or the deposit itself cannot prove a refill.
            // Retire every earlier amount for this slot together, including a walk
            // repriced at the chest. Keep the original frame IDs blocked.
            if (justEmptied is { } prior) emptiedSlots[prior.Slot] = prior.After;
            justEmptied = bound is { } put && put.Stack.VerifiedEmpty(steps[^1]!.AsObject())
                ? (put.Stack.Slot, after) : null;
        }
        reprice = completed ? null : walked;
        nextFrame = after;
        workEvidence = recordedAfterPath;
    }

    private static bool NeedsDepositReview(JsonObject receipt, JsonObject move, string after) =>
        (string?)receipt["option_id"] == "executor.move_to_tile" &&
        (bool?)receipt["selected_queue_decision_complete"] == false &&
        (bool?)receipt["selected_candidate_completed"] == false &&
        (string?)move["option_id"] == "executor.move_to_tile" &&
        (string?)move["status"] == "applied" &&
        (bool?)move["selected_queue_candidate_completed"] == false &&
        (bool?)move["selected_queue_redecision_required"] == true &&
        (bool?)move["selected_queue_lock_preserved"] == true &&
        (string?)move["queue_replan_source_state_hash"] == after &&
        (string?)move["queue_replan_stop_reason"] == "selected_transfer_could_not_rebind";

    // Only compare a verified after-frame to its own receipt. The existing
    // movement boundary validates terrain and executor-owned pause changes
    // separately or together. Never dispatch against the previous hash.
    internal static bool SameWorkFrame(string hash, string? path, SnapshotEnvelope live)
    {
        if (live.StateHash == hash) return true;
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
        try
        {
            var after = JsonSerializer.Deserialize<SnapshotEnvelope>(ContentAddressedJsonArtifactReader.ReadAllText(path));
            return after?.State is not null && after.StateHash == hash &&
                after.SchemaVersion == "snapshot.v1" && after.SchemaVersion == live.SchemaVersion &&
                after.GameTick == live.GameTick && after.GameVersion == live.GameVersion &&
                after.SaveId?.Value == live.SaveId?.Value && after.PlayerId?.Value == live.PlayerId?.Value &&
                after.InGameTime?.Value == live.InGameTime?.Value &&
                live.State is not null && SnapshotHash.MatchesStateHash(live.State, live.StateHash) &&
                SnapshotHash.MatchesStateHash(after.State, hash) &&
                CropTeacherManagedSeedOwner.SameLiveObservationBoundary(after, live, out _);
        }
        catch (Exception error) when (error is JsonException or IOException or InvalidDataException or
            UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            return false;
        }
    }

    // A completed placement alone is not evidence that storage became useful.
    // Require both the released slot and actor access at the exact new tile.
    public bool CanResumeAfterStorage(JsonObject source)
    {
        if (placement is not { } tile) return false;
        placement = null;
        var evidence = workEvidence;
        workEvidence = null;
        if (nextFrame is not { Length: > 0 } hash ||
            arrival is not { } pending || day != QueueReplanFilter.SnapshotDayKey(source) ||
            Owner(source) != (pending.Save, pending.Player) ||
            (string?)Field(source["state"]?["player"], "location_id") != tile.Map ||
            source.Deserialize<SnapshotEnvelope>() is not { } snapshot ||
            snapshot.State is null || !SnapshotHash.MatchesStateHash(snapshot.State, snapshot.StateHash) ||
            !SameWorkFrame(hash, evidence, snapshot) ||
            DailyPlanResourceBudget.KnownEmptySlots(snapshot) is not > 0 ||
            !StorageAvailable(snapshot, tile, pending.Player)) return false;
        placedChest = (tile, pending.Save, pending.Player);
        arrival = null;
        nextFrame = null;
        return true;
    }

    // Returning to storage is a new decision on a fresh snapshot. Never reuse
    // the connector hash for dispatch, renew the arrival pass, or assume a deposit.
    public void ObserveStorageReturn(JsonObject source, JsonObject? ranking, JsonObject receipt)
    {
        // Only the first fallback carries the reason. Each verified crossing may
        // pass it to exactly the map reached by that step. An interruption drops it.
        var previousMap = storageReturnMap;
        storageReturnMap = null;
        if (placedChest is not { } chest || ranking is null ||
            (string?)Field(source["state"]?["player"], "location_id") is not { Length: > 0 } from ||
            from == chest.Tile.Map ||
            (ranking["global_primary_budget_recovery"] is { } recovery
                ? (string?)recovery["reason"] != NoWorkReason
                : previousMap != from) ||
            (string?)source["state_hash"] is not { Length: > 0 } hash ||
            (string?)receipt["source_state_hash"] != hash || (string?)receipt["selected_candidate_id"] != "recovery:native_save_boundary" ||
            (string?)receipt["option_id"] != "executor.traverse_connector" ||
            (bool?)receipt["selected_candidate_completed"] != true || (bool?)receipt["queue_progress_verified"] != true ||
            !QueueReplanFilter.IsTrainingVerifiedExecution(receipt) ||
            receipt["step_results"] is not JsonArray { Count: 1 } steps || steps[0] is not JsonObject step ||
            (string?)step["option_id"] != "executor.traverse_connector" || !QueueReplanFilter.IsTrainingVerifiedExecution(step) ||
            (bool?)step["after_snapshot_fresh"] != true || (string?)step["before_state_hash"] != hash ||
            (string?)step["after_state_hash"] is not { Length: > 0 } after || after == hash ||
            after != (string?)receipt["after_state_hash"] || day != QueueReplanFilter.SnapshotDayKey(source) ||
            Owner(source) != (chest.Save, chest.Player) ||
            receipt["changed_facts"] is not JsonArray changes ||
            changes.OfType<JsonObject>().Where(f => (string?)f["path"] == "player.location_id")
                .Take(2).ToArray() is not [var crossing] ||
            (string?)crossing["before"] != from || (string?)crossing["after"] is not { Length: > 0 } to ||
            to == from) return;
        storageReturnMap = to;
    }

    public bool CanResumeOnStorageReturn(JsonObject source)
    {
        if (placedChest is not { } chest || storageReturnMap != chest.Tile.Map) return false;
        placedChest = null;
        storageReturnMap = null;
        return day == QueueReplanFilter.SnapshotDayKey(source) && Owner(source) == (chest.Save, chest.Player) &&
            (string?)Field(source["state"]?["player"], "location_id") == chest.Tile.Map &&
            (bool?)Field(source["state"]?["menus"], "active_menu")?["is_open"] == false &&
            source.Deserialize<SnapshotEnvelope>() is { State: not null } snapshot &&
            SnapshotHash.MatchesStateHash(snapshot.State, snapshot.StateHash) &&
            DailyPlanResourceBudget.KnownEmptySlots(snapshot) == 0 && StorageAvailable(snapshot, chest.Tile, chest.Player);
    }

    private static bool StorageAvailable(SnapshotEnvelope snapshot, (string Map, int X, int Y) tile, string player) =>
        SnapshotGameClockBudgetReader.CurrentTime(snapshot) is int time &&
        !GameClockBudgetPolicy.RecoveryWindowStarted(time) &&
        !CandidateOptionAvailabilityEvaluator.RequiresExclusiveRecovery(snapshot, planDayClose: true) &&
        MaterialInventoryGraphReader.TryRead(snapshot, out var graph) && graph is not null &&
        graph.PlayerId.ToString(System.Globalization.CultureInfo.InvariantCulture) == player &&
        graph.InventoryNodes.Any(n => n.InventoryKind == "chest" && n.LocationId == tile.Map &&
            n.TileX == tile.X && n.TileY == tile.Y && n.ActorUseAuthorized && n.SupplyState == "available" &&
            n.Capacity > n.Slots.Length);

    // Spend the opportunity before compilation, even if the gift is absent,
    // the command is refused, or the same frame is submitted again.
    public bool TakeHomeArrival(JsonObject? snapshot)
    {
        if (arrival is not { } pending) return false;
        arrival = null;
        if (snapshot is null || day != QueueReplanFilter.SnapshotDayKey(snapshot) ||
            Owner(snapshot) != (pending.Save, pending.Player) ||
            (string?)Field(snapshot["state"]?["player"], "location_id") is not { Length: > 0 } location ||
            Field(snapshot["state"]?["current_location"], "home_context") is not JsonObject home ||
            (bool?)home["home_available"] != true || (string?)home["current_location_id"] != location ||
            (string?)home["home_location_id"] != pending.Home) return false;
        if (location == pending.Home) return (bool?)home["current_location_is_home"] == true;
        if ((bool?)home["current_location_is_home"] == false) arrival = pending;
        return false;
    }
}
