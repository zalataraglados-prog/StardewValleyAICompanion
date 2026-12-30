using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.Training;
using StardewAI.Core.WorldModel;
using StardewAI.LiveTrainingLoop;

static partial class Program
{
    // The normal single-candidate refresh prices the trip home, not the onward
    // visit. Only its original, same-frame steps can inherit the tighter limits.
    private static void BindManagedGateBudget(SmallModelPlanEnvelope gate, JsonObject plan)
    {
        var fresh = plan.Deserialize<SmallModelPlanEnvelope>(JsonOptions)!;
        if (fresh.StateHash != gate.StateHash || fresh.GoalId != gate.GoalId ||
            fresh.ExecutionMode != gate.ExecutionMode || fresh.Steps.Length != gate.Steps.Length)
            throw new InvalidDataException("Managed pre-departure work changed its source or scope.");
        foreach (var (step, quote) in fresh.Steps.Zip(gate.Steps))
        {
            var limit = step.Parameters.SingleOrDefault(p => p.Name == PlannedDayClose.DispatchParameter);
            if (limit is null || !int.TryParse(limit.Value, out var latest) ||
                !int.TryParse(quote.Parameters.SingleOrDefault(p => p.Name == PlannedDayClose.DispatchParameter)?.Value,
                    out var bound) || bound < 0 || bound > latest)
                throw new InvalidDataException("Invalid managed pre-departure deadline.");
            limit.Value = bound.ToString();
        }
        var steps = JsonSerializer.SerializeToNode(fresh.Steps, JsonOptions);
        if (!JsonNode.DeepEquals(steps, JsonSerializer.SerializeToNode(gate.Steps, JsonOptions)))
            throw new InvalidDataException("Managed pre-departure work drifted during refresh.");
        foreach (var (raw, quoted) in plan["steps"]!.AsArray().Zip(gate.Steps))
            raw!["parameters"]!.AsArray().Single(p => p!["name"]?.ToString() == PlannedDayClose.DispatchParameter)!["value"] =
                quoted.Parameters.Single(p => p.Name == PlannedDayClose.DispatchParameter).Value;
    }

    private static string? CurrentWorkMap(SnapshotEnvelope snapshot)
    {
        if (!snapshot.State.TryGetValue("player", out var player) || player.ValueKind != JsonValueKind.Object ||
            !player.TryGetProperty("location_id", out var location) ||
            location.Deserialize<FieldEnvelope<string>>(JsonOptions) is not { Value.Length: > 0 } field ||
            !FieldEnvelopeValidator.IsReadableStatus(field.Status) ||
            !snapshot.State.TryGetValue("menus", out var menus) || menus.ValueKind != JsonValueKind.Object ||
            !menus.TryGetProperty("active_menu", out var active) ||
            active.Deserialize<FieldEnvelope<JsonElement>>(JsonOptions) is not { Status: FieldStatus.Available, Value.ValueKind: JsonValueKind.Object } menu ||
            !menu.Value.TryGetProperty("is_open", out var open) || open.ValueKind != JsonValueKind.False)
            return null;
        return field.Value;
    }

    private static bool ShouldReviewManagedClose(CropTeacherRunStep next, LiveTrainingOptions options,
        SnapshotEnvelope snapshot, bool returning) =>
        CropTeacherRunPlanner.CanReviewDayClose(next, options) &&
        (next.Stage == CropTeacherRunStageKinds.NativeSleep || !returning ||
            next.TargetLocationId == next.HomeLocationId &&
            (ActionQueueCompiler.HasDirectHomeRoute(snapshot, next.HomeLocationId) ||
             ActionQueueCompiler.HasBlockedHomeRoute(snapshot, next.HomeLocationId)));

    private static async Task<ComposedCropDispatch> ReviewCropTeacherDayCloseAsync(
        HttpClient http, LiveTrainingOptions options, int iteration, CropTeacherManagedSeedOwner owner,
        SnapshotEnvelope snapshot, CropTeacherRunStep next, CropTeacherDailySelection? exhausted,
        IReadOnlyCollection<JsonObject> suppressed, bool compareGateWork)
    {
        var inputs = new CropSeedRuntimeArtifacts(new Dictionary<string, string>());
        var source = owner.CurrentSnapshotPath;
        inputs.Pin(source);
        var ledger = inputs.Read<StrategyCommitmentLedger>(owner.CurrentLedgerPath);
        if (ledger.SourceStateHash != snapshot.StateHash || ledger.SaveId != snapshot.SaveId.Value ||
            ledger.PlayerId != snapshot.PlayerId.Value)
            throw new InvalidDataException("Managed close review requires the current same-actor ledger.");

        var excluded = FreshManagedSuppressions(snapshot, exhausted?.SuppressedForeignContinuations ?? []);
        EventCandidate? Drop(bool closing) => closing && !owner.ReturningToSleep
            ? owner.EarlierHomewardDrop(snapshot, next.HomeLocationId)
            : owner.LastWorkDrop(snapshot) ??
            (closing ? owner.LastHomewardRemainder(snapshot, next.HomeLocationId) ??
                owner.EarlierHomewardDrop(snapshot, next.HomeLocationId) : null);
        var built = await BuildManagedClosePlanAsync(http, options, snapshot, next,
            suppressed.Concat(excluded).ToArray(), owner.ReturningToSleep, Drop, compareGateWork).ConfigureAwait(false);
        inputs.Validate();
        if (built is null) return new(null, true, excluded.Count > 0 ? exhausted : null);

        var (plan, ranking, lease) = built.Value;
        var prefix = Path.Combine(options.SnapshotDir, $"crop-joint-daily-{iteration:D4}");
        var planPath = prefix + "-plan.json";
        var rankingPath = prefix + "-ranking.json";
        RecordFailedGreetings(ranking, excluded);
        await WritePortfolioJournalFileAsync(planPath, plan.ToJsonString(JsonOptions)).ConfigureAwait(false);
        await WritePortfolioJournalFileAsync(rankingPath, ranking.ToJsonString(JsonOptions)).ConfigureAwait(false);
        var decision = new CropTeacherDailySelection(next.TotalDay, ReadString(plan, "goal_id"), lease,
            new HashSet<string>(StringComparer.Ordinal), planPath, rankingPath)
        {
            SourceSnapshotPath = source, SuppressedForeignContinuations = excluded,
            DecisionReference = await owner.SaveDailyDecisionAsync(iteration, source, planPath, rankingPath, []).ConfigureAwait(false)
        };
        inputs.Validate();
        return await PrepareCropTeacherSelectedOtherGoalAsync(http, options, iteration, snapshot, decision,
            lease.CandidateAt(0), owner).ConfigureAwait(false);
    }

    private static async Task<(JsonObject Plan, JsonObject Ranking, SelectedQueueDecisionLease Lease)?>
        BuildManagedClosePlanAsync(HttpClient http, LiveTrainingOptions options, SnapshotEnvelope snapshot,
            CropTeacherRunStep next, IReadOnlyCollection<JsonObject> suppressed, bool returning, Func<bool, EventCandidate?>? reviewDrop,
            bool compareGateWork)
    {
        if (!ShouldReviewManagedClose(next, options, snapshot, returning) ||
            SnapshotGameClockBudgetReader.CurrentTime(snapshot) is not int now ||
            GameClockBudgetPolicy.RecoveryWindowStarted(now)) return null;

        // An accepted return can only yield to one independently priced local job.
        // Scope the comparison before scheduling; a mixed plan cannot supply that proof.
        string? homeboundMap = null;
        if (returning && next.Stage == CropTeacherRunStageKinds.RouteHome)
        {
            homeboundMap = CurrentWorkMap(snapshot);
            if (homeboundMap is null) return null;
            if (!ActionQueueCompiler.HasDirectHomeRoute(snapshot, next.HomeLocationId))
                return await ReviewHomeRepairAsync(http, options, snapshot, next.HomeLocationId, homeboundMap, now)
                    .ConfigureAwait(false);
        }

        // Compare with the global calendar without binding a mixed queue or opening
        // a second crop owner. Only the locked shared-source path may compile work.
        var lastSlot = homeboundMap == "Farm" && DailyPlanResourceBudget.KnownEmptySlots(snapshot) == 1;
        var drop = lastSlot ? reviewDrop?.Invoke(false) : null;
        var allowCraft = lastSlot && drop is null;
        var built = await BuildQueueFromDailyPlanExcludingDirectionsAsync(http, options, snapshot.StateHash,
            suppressed, managedCloseReview: true, homeboundMap: homeboundMap,
            allowHomeboundStorageCraft: allowCraft, allowManagedGateWork: compareGateWork && !returning &&
                next.Stage == CropTeacherRunStageKinds.RouteHome && CurrentWorkMap(snapshot) is not null).ConfigureAwait(false);
        var resolution = built.Ranking["goal_resolution"]?.AsObject();
        if (ReadString(resolution, "source_state_hash") != snapshot.StateHash || built.Response["action_queue"] is not null)
            throw new InvalidDataException("Managed close review changed the source or compiled a mixed queue.");
        var noQuotes = homeboundMap is not null && built.Response.Count == 0;
        if (noQuotes && (bool?)built.Ranking["empty_homebound_work_review"] != true) return null;
        if (!noQuotes && ReadString(built.Plan, "state_hash") != snapshot.StateHash)
            throw new InvalidDataException("Managed close plan belongs to a different snapshot.");
        if (ReadString(resolution, "status") is not ("resolved" or "no_actionable_direction") ||
            built.Ranking["objective_continuation_filter"]?["exclusive_recovery_override"]?.GetValue<bool>() == true)
            return null;

        // On the first hop the route owns only a connector, not an inventory
        // mutation. Settle any on-path pickup separately and re-read first.
        // Every walk needs its own fresh pickup and full return quote.
        if (noQuotes || built.Plan["steps"] is not JsonArray { Count: > 0 })
        {
            var map = homeboundMap ?? (!returning && next.Stage == CropTeacherRunStageKinds.RouteHome &&
                next.HomeLocationId == next.TargetLocationId &&
                ReadString(resolution, "status") == "no_actionable_direction" ? CurrentWorkMap(snapshot) : null);
            if (map is null ||
                !noQuotes && (built.Plan["steps"] is not JsonArray { Count: 0 } || !ExhaustedDay(built.Plan)) ||
                (drop ?? reviewDrop?.Invoke(true)) is not { } last || last.LocationId != map) return null;
            return await ReviewLocalDropAsync(http, options, snapshot, last, null, null).ConfigureAwait(false);
        }

        var plan = built.Plan.Deserialize<SmallModelPlanEnvelope>(JsonOptions)!;
        var lease = SelectedQueueDecisionLease.CreateFromPlan(plan, built.Ranking);
        if (lease.Candidates.Any(row => row.OptionId == "recovery.stabilize_day")) return null;
        if (!lastSlot && next.Stage == CropTeacherRunStageKinds.RouteHome) drop = reviewDrop?.Invoke(false);
        if (homeboundMap is not null)
        {
            if (lease.Candidates is not [var selected]) return null;
            var row = selected.RankedCandidate.Deserialize<PolicyEventCandidatePrediction>(JsonOptions)!;
            var eligible = row.Kind switch
            {
                "craft_storage_item" => allowCraft && DailyPlanCompiler.IsHomeboundStorageCraft(snapshot, plan, row),
                "place_storage_item" => drop is null && DailyPlanCompiler.CarriedStorageCandidate(row, homeboundMap) &&
                    await CanPlaceOnManagedReturnAsync(http, options, snapshot, next.HomeLocationId, plan, row).ConfigureAwait(false),
                _ => DailyPlanCompiler.IsHomeboundWork(snapshot, plan, row)
            };
            if (!eligible) return null;
        }
        if (drop is not null &&
            await ReviewLocalDropAsync(http, options, snapshot, drop, built.Plan, lease).ConfigureAwait(false) is { } pickup)
            return pickup;
        return (built.Plan, built.Ranking, lease);
    }

    // A blocked last leg may yield only to the actual recovery planner's repair.
    // Record it as separate native work; no connector or sleep is accepted here.
    private static async Task<(JsonObject Plan, JsonObject Ranking, SelectedQueueDecisionLease Lease)?>
        ReviewHomeRepairAsync(HttpClient http, LiveTrainingOptions options, SnapshotEnvelope snapshot,
            string home, string map, int now)
    {
        var route = await BuildNativeSaveBoundaryQueueAsync(http, options, snapshot.StateHash).ConfigureAwait(false);
        if (route.Ranking["ranked_event_candidates"] is not JsonArray { Count: 1 } rows ||
            rows[0]?.Deserialize<PolicyEventCandidatePrediction>(JsonOptions) is not
                { OptionId: "recovery.stabilize_day", Kind: "clear_obstacle_tile", Available: true,
                  AvailabilityClass: "recovery_route_repair_clearable_obstacle" } row ||
            row.LocationId != map) return null;
        string? Parameter(string name) => row.Parameters.SingleOrDefault(p => p.Name == name)?.Value;
        if (Parameter("route_repair.expected_target_location") != home ||
            Parameter("recovery.target_location_id") != home ||
            Parameter("recovery.snapshot_policy") != "clear_one_obstacle_then_fresh_snapshot" ||
            !int.TryParse(Parameter("stand_tile_x"), out var sx) ||
            !int.TryParse(Parameter("stand_tile_y"), out var sy) ||
            route.Plan.Deserialize<SmallModelPlanEnvelope>(JsonOptions) is not { CandidateAudit: [{ Decision: "accepted" } audit] } plan ||
            plan.StateHash != snapshot.StateHash || audit.CandidateId != row.CandidateId ||
            plan.Steps.LastOrDefault() is not { Kind: "clear_obstacle", TargetTileX: int x, TargetTileY: int y } clear ||
            clear.TargetLocation != map || x != row.TileX || y != row.TileY || audit.CandidateMinutes <= 0 ||
            route.Queue.Deserialize<ActionQueueEnvelope>(JsonOptions) is not { Status: "pending" } queue ||
            queue.StateHash != snapshot.StateHash || queue.Items is not ([{ OptionId: "executor.clear_obstacle" }] or
                [{ OptionId: "executor.move_to_tile" }, { OptionId: "executor.clear_obstacle" }]) ||
            !new TimeBudgetValidator().Validate(new WorldModelProjector().Project(snapshot, queue.GoalId, queue.ExecutionMode),
                queue).FitsRequiredPlusOptional ||
            ActionQueueCompiler.HomeRepairReserve(snapshot, home, sx, sy, x, y) is not int reserve ||
            GameClockBudgetPolicy.RecoveryWindowStarted(GameClockBudgetPolicy.AddClockMinutes(now, audit.CandidateMinutes + reserve)))
            return null;

        return (route.Plan, route.Ranking, SelectedQueueDecisionLease.CreateFromPlan(plan, route.Ranking));
    }

    private static async Task<bool> CanPlaceOnManagedReturnAsync(HttpClient http, LiveTrainingOptions options,
        SnapshotEnvelope snapshot, string home, SmallModelPlanEnvelope plan, PolicyEventCandidatePrediction row)
    {
        // Quote the actual entrance on this frame, without executing or adopting
        // the recovery queue. The owner must still compile its own trip after placement.
        var route = await BuildNativeSaveBoundaryQueueAsync(http, options, snapshot.StateHash).ConfigureAwait(false);
        return SingleArrivalAction(route.Queue, snapshot.StateHash, "executor.traverse_connector", out var connector) &&
            ReadQueueParameterString(connector, "expected_target_location") == home &&
            route.Ranking["ranked_event_candidates"] is JsonArray { Count: 1 } rows &&
            rows[0]?.Deserialize<PolicyEventCandidatePrediction>(JsonOptions) is { } leg &&
            DailyPlanCompiler.IsHomeboundPlacement(snapshot, plan, row, leg);
    }

    private static async Task<(JsonObject Plan, JsonObject Ranking, SelectedQueueDecisionLease Lease)?>
        ReviewLocalDropAsync(HttpClient http, LiveTrainingOptions options, SnapshotEnvelope snapshot,
            EventCandidate drop, JsonObject? plan, SelectedQueueDecisionLease? lease)
    {
        var reviewed = await CompileLocalDropAsync(http, options, snapshot, drop, plan, lease).ConfigureAwait(false);
        if (reviewed is not { } pickup) return null;
        return (pickup.Plan, pickup.Ranking, SelectedQueueDecisionLease.CreateFromPlan(
            pickup.Plan.Deserialize<SmallModelPlanEnvelope>(JsonOptions)!, pickup.Ranking));
    }

    private static async Task<(JsonObject Response, JsonObject Plan, JsonObject Queue, JsonObject Ranking)?>
        CompileLocalDropAsync(HttpClient http, LiveTrainingOptions options, SnapshotEnvelope snapshot,
            EventCandidate drop, JsonObject? plan, SelectedQueueDecisionLease? lease, bool beforeDeposit = false)
    {
        // Compare only against new discretionary travel, never a retained objective,
        // maintenance, a timed appointment or the homeward leg itself.
        var first = lease?.CandidateAt(0);
        if (!QueueReplanFilter.IsGlobalBaselineTeacher(options) || (first is null) != (plan is null) ||
            first is not null && !DailyPlanCompiler.CanPrecedeWithLocalDrop(
                first.RankedCandidate.Deserialize<PolicyEventCandidatePrediction>(JsonOptions)!, beforeDeposit ? drop : null) ||
            SnapshotGameClockBudgetReader.CurrentTime(snapshot) is not int now || GameClockBudgetPolicy.RecoveryWindowStarted(now))
            return null;
        // Allow the full quoted trip back to the original origin. Never carry that
        // predicted tile into the next selection: the magnet can stop the walk early.
        var oneWay = GameClockBudgetPolicy.TicksToGameMinutes(drop.EstimatedTicks);
        var detour = 2 * oneWay;
        if (GameClockBudgetPolicy.RecoveryWindowStarted(GameClockBudgetPolicy.AddClockMinutes(now, detour))) return null;
        foreach (var step in plan?.Deserialize<SmallModelPlanEnvelope>(JsonOptions)!.Steps ?? [])
        {
            string? Value(string name) => step.Parameters.FirstOrDefault(p => p.Name == name)?.Value;
            if (!int.TryParse(Value(PlannedDayClose.DispatchParameter), out var latest) ||
                !int.TryParse(Value("budget.candidate_start_time"), out var start) ||
                GameClockBudgetPolicy.ClockMinutesBetween(0, start) + detour > latest)
                return null;
        }

        const string option = "executor.pickup_debris";
        var (availability, rows) = await MaterializeBoundOptionAsync(http, options, snapshot.StateHash, options.Goal,
            option, JsonSerializer.SerializeToNode(drop.Parameters, JsonOptions)!.AsArray()).ConfigureAwait(false);
        if (rows is not [JsonObject row] || ReadString(row, "candidate_id") != drop.CandidateId ||
            ReadString(availability, "state_hash") != snapshot.StateHash ||
            availability["options"] is not JsonArray { Count: 1 } listed || listed[0]?["available"]?.GetValue<bool>() != true)
            return null;
        var request = JsonSerializer.Serialize(new
        {
            state_hash = snapshot.StateHash, goal_id = options.Goal, execution_mode = options.TargetExecutionMode,
            max_candidates = 1, compile_action_queue = true, ranked_event_candidates = rows
        }, JsonOptions);
        var response = await PostJsonStringAsync(http, options.BackendUrl + "/api/v1/planner/daily-plan/compile",
            WithJointDailyCalendar(WithPlannedDayClose(request), options)).ConfigureAwait(false);
        if (response["plan"] is not JsonObject pickup ||
            response["action_queue"]?.Deserialize<ActionQueueEnvelope>(JsonOptions) is not
                { Status: "pending", Items: [{ OptionId: option, Status: "pending" }] } queue ||
            queue.StateHash != snapshot.StateHash ||
            !new TimeBudgetValidator().Validate(new WorldModelProjector().Project(snapshot, queue.GoalId, queue.ExecutionMode),
                queue).FitsRequiredPlusOptional) return null;
        var ranking = new JsonObject
        {
            ["availability"] = availability, ["ranked_event_candidates"] = rows,
            ["formal_product_training_authorized"] = false
        };
        if (first is not null) ranking["deferred_candidate_id"] = first.CandidateId;
        // The pickup's dispatch limit already charges the outbound walk.
        else if (!PlannedDispatchFits(response["action_queue"]!["items"]![0]!.AsObject(),
            GameClockBudgetPolicy.AddClockMinutes(now, oneWay), recovery: false)) return null;
        return (response, pickup, response["action_queue"]!.AsObject(), ranking);
    }
}
