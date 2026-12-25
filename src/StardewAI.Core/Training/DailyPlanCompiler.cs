using System;
using System.Collections.Generic;
using System.Linq;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Strategy;

namespace StardewAI.Core.Training
{
    public sealed partial class DailyPlanCompiler
    {
        private const int MaxWaitTicksPerStep = 600;
        private readonly struct DialogueShopResponseSpec
        {
            public DialogueShopResponseSpec(string dialogueKey, string responseKey, string shopId)
            {
                DialogueKey = dialogueKey;
                ResponseKey = responseKey;
                ShopId = shopId;
            }

            public string DialogueKey { get; }
            public string ResponseKey { get; }
            public string ShopId { get; }
        }

        private readonly struct AdditionalConsumedReservation
        {
            public AdditionalConsumedReservation(string qualifiedItemId, int amount, int available)
            {
                QualifiedItemId = qualifiedItemId;
                Amount = amount;
                Available = available;
            }

            public string QualifiedItemId { get; }
            public int Amount { get; }
            public int Available { get; }
        }

        public SmallModelPlanEnvelope Compile(
            IEnumerable<PolicyEventCandidatePrediction> candidates,
            string stateHash,
            string goalId = "daily.closed_loop",
            string executionMode = "training_singleplayer",
            int maxCandidates = 4,
            int? availableMinutes = null,
            int? energyBudget = null)
            => CompileCore(candidates, stateHash, goalId, executionMode, maxCandidates, availableMinutes, energyBudget, null);

        private SmallModelPlanEnvelope CompileCore(
            IEnumerable<PolicyEventCandidatePrediction> candidates,
            string stateHash,
            string goalId,
            string executionMode,
            int maxCandidates,
            int? availableMinutes,
            int? energyBudget,
            JointCalendarBudget? calendar,
            ISet<string>? requiredCandidates = null,
            ISet<string>? primaryCandidates = null,
            bool nativeStoryInterrupt = false,
            int? emptyInventorySlots = null,
            PolicyEventCandidatePrediction? storagePreparation = null,
            SnapshotEnvelope? routeSnapshot = null,
            PolicyEventCandidatePrediction? localWork = null,
            PlannedDayClose? close = null, LocalComparison? comparison = null, bool refreshExtras = false)
        {
            var steps = new List<SmallModelPlanStep>();
            var collectionRoutes = new CandidateOptionAvailabilityEvaluator.ProjectedStandRoutes();
            var audit = new List<SmallModelPlanCandidateAudit>();
            var remainingMinutes = availableMinutes;
            var remainingEnergy = energyBudget;
            var reservedCatchSlots = 0;
            var selected = 0;
            var rollingHorizonReplanBarrierAccepted = false;
            var maxAcceptedCandidates = Math.Max(1, maxCandidates);
            var reservedTargets = new HashSet<string>(StringComparer.Ordinal);
            var materials = new MaterialReservations();
            var shopSpending = new Dictionary<int, long>();
            var reservedDebrisTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var reservedDecisionGroups = new HashSet<string>(StringComparer.Ordinal);
            var departures = new HashSet<(string, int, int, string, int, int, string)>();
            string? arrivalMap = null;
            var orderedCandidates = OrderedCandidates(candidates).ToArray();
            if (comparison is not null) orderedCandidates = comparison.Order(orderedCandidates);
            var pendingRequired = new HashSet<string>(requiredCandidates ?? new HashSet<string>(), StringComparer.Ordinal);
            var sharedDeparture = pendingRequired.Count == 0 && calendar is not null && primaryCandidates?.Count == 1
                ? SharedDepartureBeforeOpening(orderedCandidates, primaryCandidates.Single(), calendar, availableMinutes)
                : null;
            var beforePrimary = storagePreparation ?? localWork ?? sharedDeparture;
            var primaryScheduled = primaryCandidates is null;
            var requiredShops = new HashSet<string>(orderedCandidates.Where(row => pendingRequired.Contains(row.CandidateId) &&
                row.Kind == "buy_shop_item" && !string.IsNullOrWhiteSpace(row.ShopId)).Select(row => row.ShopId), StringComparer.OrdinalIgnoreCase);
            var primaryShops = primaryCandidates is null ? null : new HashSet<string>(orderedCandidates.Where(row => primaryCandidates.Contains(row.CandidateId) &&
                row.Kind == "buy_shop_item" && !string.IsNullOrWhiteSpace(row.ShopId)).Select(row => row.ShopId), StringComparer.OrdinalIgnoreCase);
            bool RequiredOrPrerequisite(PolicyEventCandidatePrediction row) => requiredCandidates?.Contains(row.CandidateId) == true ||
                row.Kind == "interact_endpoint" && requiredShops.Contains(row.ShopId);
            bool PrimaryOrPrerequisite(PolicyEventCandidatePrediction row) => primaryCandidates?.Contains(row.CandidateId) == true ||
                row.Kind == "interact_endpoint" && primaryShops?.Contains(row.ShopId) == true;
            var prioritizedCandidates = orderedCandidates.OrderBy(row =>
                RequiredOrPrerequisite(row) || row == beforePrimary ? 0 : PrimaryOrPrerequisite(row) ? 1 : 2);
            foreach (var candidate in prioritizedCandidates)
            {
                var departAt = calendar is not null && sharedDeparture is null &&
                    (orderedCandidates.Length == 1 || RequiredOrPrerequisite(candidate) ||
                     primaryCandidates?.Contains(candidate.CandidateId) == true)
                    ? ShopDepartureTime(candidate) : null;
                var waitTicks = calendar?.RemainingWaitTicks(candidate, departAt) ?? candidate.ScheduledWaitCost ?? 0;
                var rollingDeferred = string.Equals(candidate.TimelineStatus, "deferred", StringComparison.Ordinal) && waitTicks > 0;
                var waitSteps = rollingDeferred
                    ? WaitSteps(candidate, waitTicks, departAt).Take(1).ToArray()
                    : WaitSteps(candidate, waitTicks).ToArray();
                var candidateSteps = rollingDeferred
                    ? Array.Empty<SmallModelPlanStep>()
                    : CandidateSteps(candidate, nativeStoryInterrupt).ToArray();
                if (waitSteps.Length == 0 && steps.Count > 0 && ReusesShippingStand(steps[^1], candidateSteps))
                    candidateSteps = new[] { candidateSteps[1] };
                var effectiveEnergyCost = Math.Max(0, candidate.EnergyCost);
                var candidateMinutes = waitSteps
                    .Concat(candidateSteps)
                    .Sum(step => step.EstimatedMinutes ?? TicksToMinutes(step.WaitTicks ?? candidate.EstimatedTicks));
                if (candidateSteps.Length == 3 && candidateSteps[1].Kind == "buy_shop_item" &&
                    candidateSteps[0].Kind == "buy_shop_item" && candidateSteps[2].Kind == "close_menu" &&
                    (remainingMinutes < candidateMinutes ||
                     calendar?.BlockReason(candidate, candidateMinutes, rollingDeferred) is not null))
                {
                    candidateMinutes -= candidateSteps[1].EstimatedMinutes!.Value;
                    candidateSteps = new[] { candidateSteps[0], candidateSteps[2] };
                }
                if (rollingHorizonReplanBarrierAccepted)
                {
                    audit.Add(CandidateAudit(
                        candidate,
                        "skipped",
                        new[] { "rolling_horizon_fresh_replan_barrier" },
                        candidateMinutes,
                        remainingMinutes,
                        remainingMinutes,
                        remainingEnergy,
                        remainingEnergy));
                    continue;
                }
                if (comparison?.Deferred.Contains(candidate) == true)
                {
                    audit.Add(CandidateAudit(candidate, "skipped", ["optional_local_detour_deferred"],
                        candidateMinutes, remainingMinutes, remainingMinutes, remainingEnergy, remainingEnergy));
                    continue;
                }
                if (steps.Count > 0 && (comparison?.Reasons.ContainsKey(candidate) == true ||
                    refreshExtras && primaryScheduled && !RequiredOrPrerequisite(candidate) &&
                    !PrimaryOrPrerequisite(candidate) && candidate != beforePrimary && Discretionary(candidate)))
                {
                    audit.Add(CandidateAudit(candidate, "skipped", ["optional_local_recheck_after_work"],
                        candidateMinutes, remainingMinutes, remainingMinutes, remainingEnergy, remainingEnergy));
                    continue;
                }
                if (pendingRequired.Count > 0 && !RequiredOrPrerequisite(candidate))
                {
                    audit.Add(CandidateAudit(candidate, "skipped", new[] { "required_work_not_fully_scheduled" }, candidateMinutes,
                        remainingMinutes, remainingMinutes, remainingEnergy, remainingEnergy));
                    continue;
                }
                if (!primaryScheduled && !RequiredOrPrerequisite(candidate) && !PrimaryOrPrerequisite(candidate) &&
                    candidate != beforePrimary)
                {
                    audit.Add(CandidateAudit(candidate, "skipped", new[] { "primary_goal_work_not_scheduled" }, candidateMinutes,
                        remainingMinutes, remainingMinutes, remainingEnergy, remainingEnergy));
                    continue;
                }
                if (candidateSteps.Length == 0 && waitSteps.Length == 0)
                {
                    var unsupportedReasons =
                        DailyPlanCandidateCapabilityCatalog.TryGet(candidate.Kind, out var capability) &&
                        !capability.Compilable
                            ? new[] { "candidate_kind_known_but_not_executable", capability.BlockReason }
                            : new[] { "unsupported_candidate_kind_or_missing_required_candidate_fields" };
                    audit.Add(CandidateAudit(
                        candidate,
                        "skipped",
                        unsupportedReasons,
                        candidateMinutes,
                        remainingMinutes,
                        remainingMinutes,
                        remainingEnergy,
                        remainingEnergy));
                    continue;
                }

                var departure = calendar is not null && !rollingDeferred ? ResolvedDeparture(candidate) : null;
                var localPlant = candidate.Kind == "plant_seed_tile" &&
                    !string.IsNullOrEmpty(CandidateParameter(candidate, LocalPlantingSupply.Marker));
                if (localPlant && steps.Count > 0)
                {
                    audit.Add(CandidateAudit(candidate, "skipped", new[] { "local_planting_recheck_after_prior_work" },
                        candidateMinutes, remainingMinutes, remainingMinutes, remainingEnergy, remainingEnergy));
                    continue;
                }
                var storageSupport = candidate.Kind is "craft_storage_item" or "place_storage_item" or "transfer_inventory_item" &&
                    !string.IsNullOrEmpty(CandidateParameter(candidate, CandidateOptionAvailabilityEvaluator.TeacherStorage));
                if (storageSupport && steps.Count > 0)
                {
                    audit.Add(CandidateAudit(candidate, "skipped", new[] { "storage_recheck_after_prior_work" },
                        candidateMinutes, remainingMinutes, remainingMinutes, remainingEnergy, remainingEnergy));
                    continue;
                }
                if (!RequiredOrPrerequisite(candidate) && primaryScheduled)
                {
                    // A catch may fill a new stack. Recheck optional pickups and exits after the
                    // last known slot is at risk, without predicting the catch or crediting a sale.
                    if (emptyInventorySlots is > 0 && reservedCatchSlots >= emptyInventorySlots &&
                        (candidateSteps.Any(IsInventoryCollection) || departure.HasValue))
                    {
                        audit.Add(CandidateAudit(candidate, "skipped", new[] { "inventory_recheck_after_catch" },
                            candidateMinutes, remainingMinutes, remainingMinutes, remainingEnergy, remainingEnergy));
                        continue;
                    }
                    // An alternative exit or a local errand is not reachable just
                    // because deduplicating the first hop freed a calendar slot.
                    var duplicate = departure.HasValue && departures.Contains(departure.Value);
                    if (duplicate || arrivalMap is not null && !string.IsNullOrWhiteSpace(candidate.LocationId) &&
                        !string.Equals(arrivalMap, candidate.LocationId, StringComparison.Ordinal))
                    {
                        var reason = duplicate ? "shared_departure_recheck_after_arrival" : "departure_source_map_changed";
                        audit.Add(CandidateAudit(candidate, "skipped", new[] { reason },
                            candidateMinutes, remainingMinutes, remainingMinutes, remainingEnergy, remainingEnergy));
                        continue;
                    }
                    // Fresh inventory can change which trip is useful. Keep same-map
                    // work and committed departures, but reconsider optional exits.
                    if (departure.HasValue && primaryCandidates is not null && !PrimaryOrPrerequisite(candidate) &&
                        InventoryDepartureRecheck(steps) is { } recheck)
                    {
                        audit.Add(CandidateAudit(candidate, "skipped", new[] { recheck },
                            candidateMinutes, remainingMinutes, remainingMinutes, remainingEnergy, remainingEnergy));
                        continue;
                    }
                    if (PlanTileProjection.DisplacesInteraction(steps, candidateSteps))
                    {
                        audit.Add(CandidateAudit(candidate, "skipped", new[] { "interaction_recheck_after_move" },
                            candidateMinutes, remainingMinutes, remainingMinutes, remainingEnergy, remainingEnergy));
                        continue;
                    }
                }

                var use = MaterialReservations.Project(candidate);
                var reservationConflicts = CandidateReservationConflicts(
                    candidate,
                    reservedTargets,
                    materials,
                    use,
                    reservedDebrisTargets,
                    reservedDecisionGroups);
                if (reservationConflicts.Length > 0)
                {
                    audit.Add(CandidateAudit(
                        candidate,
                        "skipped",
                        reservationConflicts,
                        candidateMinutes,
                        remainingMinutes,
                        remainingMinutes,
                        remainingEnergy,
                        remainingEnergy));
                    continue;
                }

                if (selected >= maxAcceptedCandidates)
                {
                    audit.Add(CandidateAudit(
                        candidate,
                        "skipped",
                        new[] { "max_candidates_reached" },
                        candidateMinutes,
                        remainingMinutes,
                        remainingMinutes,
                        remainingEnergy,
                        remainingEnergy));
                    continue;
                }

                if (routeSnapshot is not null && candidateSteps is [{ Kind: "fill_pet_bowl" } fill] &&
                    !AdjacentWorkApproach.CanFollowWatering(routeSnapshot, steps, fill))
                {
                    audit.Add(CandidateAudit(candidate, "skipped", ["watering_can_recheck_required"],
                        candidateMinutes, remainingMinutes, remainingMinutes, remainingEnergy, remainingEnergy));
                    continue;
                }

                var adjacentWork = candidateSteps is [var work] && AdjacentWorkApproach.Applies(work) ||
                    candidateSteps is [{ Kind: "select_safe_item_slot" }, { Kind: "pet_interact" }];
                if (routeSnapshot is not null && steps.Count > 0 && !adjacentWork &&
                    (!RebindStationaryApproach(routeSnapshot, steps, candidate, ref candidateSteps) ||
                     !RepriceEmbeddedApproach(routeSnapshot, steps, candidate, candidateSteps,
                         collectionRoutes, ref candidateMinutes)))
                {
                    audit.Add(CandidateAudit(candidate, "skipped", new[] { "route_origin_recheck_required" },
                        candidateMinutes, remainingMinutes, remainingMinutes, remainingEnergy, remainingEnergy));
                    continue;
                }

                if (routeSnapshot is not null &&
                    (adjacentWork ? candidateSteps[^1] : candidateSteps.FirstOrDefault()) is { } travel &&
                    (adjacentWork || travel.Kind is "move_to_tile" or "traverse_connector" or "harvest_crop" or "collect_spawned_object") &&
                    (steps.Count > 0 || travel.Kind != "traverse_connector"))
                {
                    var originalMinutes = travel.EstimatedMinutes ?? TicksToMinutes(candidate.EstimatedTicks);
                    var priced = adjacentWork
                        ? AdjacentWorkApproach.TryBudget(routeSnapshot, steps, travel, candidate.EstimatedTicks)
                        : travel.Kind is "harvest_crop" or "collect_spawned_object"
                        ? TryBudgetCollection(routeSnapshot, steps, travel, candidate, collectionRoutes)
                        : Execution.ActionQueueCompiler.TryBudgetTravel(routeSnapshot, steps, travel,
                            CandidateInt(candidate, "route_distance_tiles"),
                            candidateSteps is [_, { Kind: "clear_obstacle" }] &&
                            !CandidateInt(candidate, "teacher_route.movement_game_minutes").HasValue);
                    if (!priced)
                    {
                        audit.Add(CandidateAudit(candidate, "skipped", new[] { "route_origin_recheck_required" },
                            candidateMinutes, remainingMinutes, remainingMinutes, remainingEnergy, remainingEnergy));
                        continue;
                    }
                    candidateMinutes += (travel.EstimatedMinutes ?? originalMinutes) - originalMinutes;
                    if (travel.EstimatedMinutes == 0 && steps.Count > 0 &&
                        candidateSteps is [{ Kind: "move_to_tile" }, { Kind: "clear_obstacle" } swing] &&
                        PlanTileProjection.RouteOrigin(routeSnapshot, steps, travel.TargetLocation) is { } previous &&
                        previous.X == travel.TargetTileX && previous.Y == travel.TargetTileY)
                        candidateSteps = [swing];
                }

                // Recheck future hops after dispatch; admission still needs enough
                // budget for the itinerary, not just for the first leg.
                var routeMinutes = calendar is not null && !rollingDeferred
                    ? AdmissionRouteMinutes(candidate, candidateMinutes) : candidateMinutes;
                var ticketMinutes = 0;
                if (!rollingDeferred && candidate.OptionId == "social.watch_movie" &&
                    CandidateInt(candidate, "continuation.movie_tickets_missing") is int missing && missing is 1 or 2)
                    ticketMinutes = candidate.Kind == "buy_shop_item" ? missing - 1 : missing + 1;
                var requiredMinutes = (int)Math.Min(int.MaxValue, (long)routeMinutes + ticketMinutes);
                if (close is not null && remainingMinutes.HasValue && requiredMinutes <= remainingMinutes.Value)
                {
                    var tail = close.Reserve(candidate, steps, candidateSteps, rollingDeferred);
                    if (!tail.HasValue)
                    {
                        audit.Add(CandidateAudit(candidate, "skipped", new[] { "planned_return_unverified" },
                            requiredMinutes, remainingMinutes, remainingMinutes, remainingEnergy, remainingEnergy));
                        continue;
                    }
                    requiredMinutes += tail.Value;
                }
                if (remainingMinutes.HasValue && requiredMinutes > remainingMinutes.Value)
                {
                    audit.Add(CandidateAudit(
                        candidate,
                        "skipped",
                        new[] { "aggregate_time_budget_exceeded" },
                        requiredMinutes,
                        remainingMinutes,
                        remainingMinutes,
                        remainingEnergy,
                        remainingEnergy));
                    continue;
                }

                var mineStone = !rollingDeferred && CandidateParameter(candidate, "execution_option_id") == "executor.mine_stone";
                var unknownStoneCost = mineStone && candidate.EnergyCost < 0;
                if (unknownStoneCost || remainingEnergy.HasValue &&
                    (effectiveEnergyCost > remainingEnergy.Value ||
                     (mineStone || close is not null && effectiveEnergyCost > 0) && effectiveEnergyCost == remainingEnergy.Value))
                {
                    audit.Add(CandidateAudit(
                        candidate,
                        "skipped",
                        new[] { unknownStoneCost ? "mine_stone_energy_cost_unavailable" : "aggregate_energy_budget_exceeded" },
                        candidateMinutes,
                        remainingMinutes,
                        remainingMinutes,
                        remainingEnergy,
                        remainingEnergy));
                    continue;
                }

                var calendarBlock = calendar?.BlockReason(candidate, candidateMinutes, rollingDeferred, departAt, routeMinutes);
                if (calendarBlock is not null)
                {
                    audit.Add(CandidateAudit(candidate, "skipped", new[] { calendarBlock }, routeMinutes,
                        remainingMinutes, remainingMinutes, remainingEnergy, remainingEnergy));
                    continue;
                }

                (int? Earliest, int Latest) window = default;
                if (close is not null)
                {
                    var onward = routeMinutes - candidateMinutes;
                    window = JointCalendarBudget.FirstFinishWindow(candidate, onward, rollingDeferred);
                    if (!rollingDeferred && !close.AllowsSocialTrip(candidate, calendar!.ProjectedFinishMinute(routeMinutes),
                        onward, ref window))
                    {
                        audit.Add(CandidateAudit(candidate, "skipped", new[] { "projected_social_schedule_conflict" },
                            routeMinutes, remainingMinutes, remainingMinutes, remainingEnergy, remainingEnergy));
                        continue;
                    }
                }

                // Planning hint only: the action compiler independently reads the live quote and ledger.
                if (!rollingDeferred && candidate.Kind == "buy_shop_item" &&
                    CandidateInt(candidate, "budget.shop_currency") is int currency &&
                    CandidateInt(candidate, "budget.shop_available") is int limit)
                {
                    long total = shopSpending.GetValueOrDefault(currency) + candidateSteps
                        .Where(s => s.Kind == "buy_shop_item")
                        .Sum(s => (long)(Infrastructure.SnapshotValueReader.ReadIntParameter(s.Parameters, "expected_unit_price") ?? 0));
                    if (total > limit)
                    {
                        audit.Add(CandidateAudit(candidate, "skipped", ["payment_currency_reserved"],
                            candidateMinutes, remainingMinutes, remainingMinutes, remainingEnergy, remainingEnergy));
                        continue;
                    }
                    shopSpending[currency] = total;
                }
                var nextRemainingMinutes = remainingMinutes.HasValue ? Math.Max(0, remainingMinutes.Value - candidateMinutes) : (int?)null;
                var nextRemainingEnergy = remainingEnergy.HasValue ? Math.Max(0, remainingEnergy.Value - effectiveEnergyCost) : (int?)null;
                var acceptedSteps = waitSteps
                    .Concat(candidateSteps)
                    .Select(step => AnnotateBudget(
                        step,
                        candidate,
                        selected,
                        candidateMinutes,
                        remainingMinutes,
                        nextRemainingMinutes,
                        remainingEnergy,
                        nextRemainingEnergy))
                    .Select(step => calendar?.Annotate(step, candidateMinutes) ?? step)
                    .ToArray();
                if (close is not null)
                    PlannedDayClose.Stamp(acceptedSteps, requiredMinutes - candidateMinutes, candidateMinutes,
                        PlannedDayClose.IsHomeAction(candidate), window);
                if (acceptedSteps is [{ Kind: "buy_shop_item" } buy, { Kind: "close_menu" }] &&
                    candidate.OptionId == "economy.buy_supplies" &&
                    (pendingRequired.Contains(candidate.CandidateId) ||
                     primaryCandidates?.Count == 1 && primaryCandidates.Contains(candidate.CandidateId)))
                    buy.Parameters = buy.Parameters.Append(Parameter("visit.explicit_order", "true")).ToArray();
                if (SharesTransferStand(steps.LastOrDefault(), acceptedSteps))
                    acceptedSteps = acceptedSteps[1..];
                steps.AddRange(acceptedSteps);
                if (departure is { } hop)
                {
                    departures.Add(hop);
                    arrivalMap = hop.Destination;
                }
                audit.Add(CandidateAudit(
                    candidate,
                    "accepted",
                    comparison?.Reasons.TryGetValue(candidate, out var localReason) == true
                        ? new[] { "fits_aggregate_budget", localReason }
                    : candidate == storagePreparation
                        ? new[] { "fits_aggregate_budget", candidate.Kind == "transfer_inventory_item"
                            ? "in_place_deposit_before_shipping_replan" : "in_place_storage_before_shipping_replan" }
                    : candidate == localWork
                        ? new[] { "fits_aggregate_budget", "shorter_local_work_before_same_shipment" }
                    : candidate == sharedDeparture
                        ? new[] { "fits_aggregate_budget", "shared_route_before_primary_opening" }
                        : rollingDeferred
                            ? new[] { "fits_aggregate_budget", "rolling_horizon_wait_then_refresh_snapshot" }
                            : new[] { "fits_aggregate_budget" },
                    candidateMinutes,
                    remainingMinutes,
                    nextRemainingMinutes,
                    remainingEnergy,
                    nextRemainingEnergy));
                if (remainingMinutes.HasValue)
                {
                    remainingMinutes = nextRemainingMinutes;
                }

                if (remainingEnergy.HasValue)
                {
                    remainingEnergy = nextRemainingEnergy;
                }

                if (!rollingDeferred)
                {
                    if (emptyInventorySlots is > 0)
                        reservedCatchSlots += acceptedSteps.Count(step => step.Kind == "catch_fish");
                    materials.Accept(use);
                    ReserveCandidate(candidate, reservedTargets, reservedDebrisTargets, reservedDecisionGroups);
                    // Keep the selected objective through its own continuation, not
                    // unrelated work based on the old map, menu or pot network.
                    rollingHorizonReplanBarrierAccepted =
                        comparison?.Reasons.ContainsKey(candidate) == true ||
                        (localWork is not null && primaryCandidates?.Contains(candidate.CandidateId) == true) ||
                        localPlant || storageSupport || candidate == sharedDeparture || departAt.HasValue ||
                        (adjacentWork && routeSnapshot is not null && AdjacentWorkApproach.RequiresRefresh(routeSnapshot, candidateSteps[^1])) ||
                        candidate.OptionId == "social.watch_movie" ||
                        candidate.Kind is "special_order_board_open" or "special_order_board_dialogue_advance" ||
                        (candidate.OptionId == "inventory.transfer_item" &&
                            !string.IsNullOrWhiteSpace(CandidateParameter(candidate, CandidateOptionAvailabilityEvaluator.MineSupply))) ||
                        (primaryCandidates?.Contains(candidate.CandidateId) == true && ChangesCrabPotPlan(candidate)) ||
                        (candidate.Kind is "interact_endpoint" or "route_connector_tile" &&
                            CrabPotSupplyIdentity.Matches(candidate)) ||
                        (candidate.Kind == "route_connector_tile" && candidate.OptionId == "mining.reach_depth" &&
                            CandidateParameter(candidate, "grandpa_skull_key_ingress") == "true");
                }
                else
                {
                    rollingHorizonReplanBarrierAccepted = true;
                }
                calendar?.Accept(candidateMinutes);
                if (primaryCandidates?.Contains(candidate.CandidateId) == true) primaryScheduled = true;
                if (!rollingDeferred) pendingRequired.Remove(candidate.CandidateId);
                selected++;
            }

            return new SmallModelPlanEnvelope
            {
                PlanId = "daily_plan." + Guid.NewGuid().ToString("N"),
                SourceModel = "StardewAI.Core.Training.DailyPlanCompiler",
                StateHash = stateHash,
                GoalId = goalId,
                ExecutionMode = executionMode,
                Actor = ExecutionTargetProfiles.CreateActor(executionMode),
                PlanType = "daily_candidate_plan",
                Steps = steps.ToArray(),
                CandidateAudit = audit.ToArray(),
                PrimaryCandidateIds = primaryCandidates?.OrderBy(id => id, StringComparer.Ordinal).ToArray()
            };
        }

        private static SmallModelPlanCandidateAudit CandidateAudit(
            PolicyEventCandidatePrediction candidate,
            string decision,
            string[] reasons,
            int candidateMinutes,
            int? remainingMinutesBefore,
            int? remainingMinutesAfter,
            int? remainingEnergyBefore,
            int? remainingEnergyAfter)
        {
            return new SmallModelPlanCandidateAudit
            {
                CandidateId = candidate.CandidateId,
                Kind = candidate.Kind,
                Decision = decision,
                Reasons = reasons,
                CandidateMinutes = candidateMinutes,
                CandidateEnergyCost = candidate.EnergyCost,
                RemainingMinutesBefore = remainingMinutesBefore,
                RemainingMinutesAfter = remainingMinutesAfter,
                RemainingEnergyBefore = remainingEnergyBefore,
                RemainingEnergyAfter = remainingEnergyAfter
            };
        }

        private static SmallModelPlanStep AnnotateBudget(
            SmallModelPlanStep step,
            PolicyEventCandidatePrediction candidate,
            int acceptedCandidateIndex,
            int candidateMinutes,
            int? remainingMinutesBefore,
            int? remainingMinutesAfter,
            int? remainingEnergyBefore,
            int? remainingEnergyAfter)
        {
            var parameters = new List<SmallModelActionParameter>(step.Parameters ?? Array.Empty<SmallModelActionParameter>())
            {
                Parameter("budget.accepted_candidate_index", acceptedCandidateIndex.ToString()),
                Parameter("budget.candidate_minutes", candidateMinutes.ToString()),
                Parameter("budget.candidate_energy_cost", candidate.EnergyCost.ToString())
            };
            if (remainingMinutesBefore.HasValue)
            {
                parameters.Add(Parameter("budget.remaining_minutes_before", remainingMinutesBefore.Value.ToString()));
            }
            if (remainingMinutesAfter.HasValue)
            {
                parameters.Add(Parameter("budget.remaining_minutes_after", remainingMinutesAfter.Value.ToString()));
            }
            if (remainingEnergyBefore.HasValue)
            {
                parameters.Add(Parameter("budget.remaining_energy_before", remainingEnergyBefore.Value.ToString()));
            }
            if (remainingEnergyAfter.HasValue)
            {
                parameters.Add(Parameter("budget.remaining_energy_after", remainingEnergyAfter.Value.ToString()));
            }

            var constraints = new List<string>(step.SafetyConstraints ?? Array.Empty<string>())
            {
                "daily_plan_aggregate_budget_checked"
            };
            if (remainingMinutesBefore.HasValue)
            {
                constraints.Add("daily_plan_time_budget_checked");
            }
            if (remainingEnergyBefore.HasValue)
            {
                constraints.Add("daily_plan_energy_budget_checked");
            }

            step.Parameters = parameters.ToArray();
            step.SafetyConstraints = constraints.Distinct(StringComparer.Ordinal).ToArray();
            return step;
        }

        private static IEnumerable<PolicyEventCandidatePrediction> OrderedCandidates(IEnumerable<PolicyEventCandidatePrediction> candidates)
        {
            var candidatesArray = candidates
                .Where(candidate => candidate.TimelineStatus != "blocked")
                .ToArray();
            var shopOpenRanks = candidatesArray
                .Where(candidate => candidate.Kind == "interact_endpoint" && !string.IsNullOrWhiteSpace(candidate.ShopId))
                .GroupBy(candidate => candidate.ShopId, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(
                    group => group.Key,
                    group => group.Min(candidate => candidate.Rank <= 0 ? int.MaxValue : candidate.Rank),
                    StringComparer.OrdinalIgnoreCase);

            return candidatesArray
                .OrderBy(candidate => SequenceRank(candidate, shopOpenRanks))
                .ThenBy(candidate => ShopSequenceBias(candidate, shopOpenRanks))
                .ThenBy(candidate => candidate.TimelineStatus == "ready_now" ? 0 : 1)
                .ThenBy(candidate => candidate.ScheduledWaitCost ?? 0)
                .ThenByDescending(candidate => candidate.Score)
                .ThenBy(candidate => candidate.CandidateId, StringComparer.Ordinal);
        }

        private static int SequenceRank(
            PolicyEventCandidatePrediction candidate,
            IReadOnlyDictionary<string, int> shopOpenRanks)
        {
            if (candidate.Kind == "buy_shop_item" &&
                !string.IsNullOrWhiteSpace(candidate.ShopId) &&
                shopOpenRanks.TryGetValue(candidate.ShopId, out var openRank))
            {
                return openRank;
            }

            return candidate.Rank <= 0 ? int.MaxValue : candidate.Rank;
        }

        private static string[] CandidateReservationConflicts(
            PolicyEventCandidatePrediction candidate,
            ISet<string> reservedTargets,
            MaterialReservations materials,
            MaterialDebit[] use,
            ISet<string> reservedDebrisTargets,
            ISet<string> reservedDecisionGroups)
        {
            var reasons = new List<string>();
            var decisionGroup = CandidateDecisionGroup(candidate);
            if (!string.IsNullOrWhiteSpace(decisionGroup) && reservedDecisionGroups.Contains(decisionGroup))
            {
                reasons.Add("daily_plan_mutually_exclusive_decision_already_reserved");
            }
            var target = SingleUseTargetKey(candidate);
            if (!string.IsNullOrWhiteSpace(target) && reservedTargets.Contains(target))
            {
                reasons.Add("daily_plan_target_tile_already_reserved");
            }

            materials.Check(candidate.Kind, use, reasons);

            var debrisTarget = DebrisReservationKey(candidate);
            if (!string.IsNullOrWhiteSpace(debrisTarget) &&
                reservedDebrisTargets.Contains(debrisTarget))
            {
                reasons.Add("daily_plan_debris_target_already_reserved");
            }

            return reasons.ToArray();
        }

        private static void ReserveCandidate(
            PolicyEventCandidatePrediction candidate,
            ISet<string> reservedTargets,
            ISet<string> reservedDebrisTargets,
            ISet<string> reservedDecisionGroups)
        {
            var decisionGroup = CandidateDecisionGroup(candidate);
            if (!string.IsNullOrWhiteSpace(decisionGroup))
            {
                reservedDecisionGroups.Add(decisionGroup);
            }

            var target = SingleUseTargetKey(candidate);
            if (!string.IsNullOrWhiteSpace(target))
            {
                reservedTargets.Add(target);
            }

            var debrisTarget = DebrisReservationKey(candidate);
            if (!string.IsNullOrWhiteSpace(debrisTarget))
            {
                reservedDebrisTargets.Add(debrisTarget);
            }
        }

        private static string CandidateDecisionGroup(PolicyEventCandidatePrediction candidate)
        {
            return candidate.Kind == "choose_profession"
                ? "active_level_up_profession_choice"
                : string.Empty;
        }

        private static string DebrisReservationKey(
            PolicyEventCandidatePrediction candidate)
        {
            var debrisIndex = CandidateParameter(candidate, "debris_index");
            if (string.IsNullOrWhiteSpace(debrisIndex))
            {
                debrisIndex = ParseValue(
                    candidate.ExpectedEffect,
                    "debris_index=");
            }
            if (string.IsNullOrWhiteSpace(debrisIndex))
            {
                return string.Empty;
            }

            var executionOptionId = ParseValue(
                candidate.ExpectedEffect,
                "execution_option_id=");
            if (candidate.Kind != "pickup_debris_item" &&
                !string.Equals(
                    executionOptionId,
                    "executor.pickup_debris",
                    StringComparison.Ordinal))
            {
                return string.Empty;
            }

            var targetX = candidate.TileX?.ToString() ??
                CandidateParameter(candidate, "target_tile_x");
            var targetY = candidate.TileY?.ToString() ??
                CandidateParameter(candidate, "target_tile_y");
            var itemId = !string.IsNullOrWhiteSpace(candidate.QualifiedItemId)
                ? candidate.QualifiedItemId
                : CandidateParameter(candidate, "qualified_item_id");
            return candidate.LocationId + "|" + debrisIndex + "|" +
                targetX + "," + targetY + "|" + itemId;
        }

        private static string SingleUseTargetKey(PolicyEventCandidatePrediction candidate)
        {
            // Different high-level goals can project the same one-shot action.
            // Keep e.g. collecting and reloading a machine distinct.
            if (candidate.Kind is not ("plant_seed_tile" or "apply_fertilizer_tile" or "load_machine_input_tile" or
                    "collect_machine_output_tile" or "harvest_crop_tile" or "collect_spawned_object") ||
                !candidate.TileX.HasValue || !candidate.TileY.HasValue)
            {
                return string.Empty;
            }

            var location = string.IsNullOrWhiteSpace(candidate.LocationId) ? "current_location" : candidate.LocationId;
            return candidate.Kind + ":" + location + ":" + candidate.TileX.Value + "," + candidate.TileY.Value;
        }

        private static string PlantSeedId(PolicyEventCandidatePrediction candidate)
        {
            return candidate.Kind == "plant_seed_tile"
                ? !string.IsNullOrWhiteSpace(candidate.ItemId) ? candidate.ItemId : ParseValue(candidate.ExpectedEffect, "seed_id=")
                : string.Empty;
        }

        private static int? InventorySlotReservationKey(PolicyEventCandidatePrediction candidate)
        {
            // These are source slots, not destination, tool, safe or restore slots.
            if (candidate.Kind == "route_connector_tile" &&
                candidate.OptionId is "community_center.donate_bundle_items" or "museum.donate_items" or
                    "island.field_office_donate" or "quest.advance" or "social.gift_npc")
                return CandidateInt(candidate, "continuation.inventory_slot_index") ??
                    CandidateInt(candidate, "continuation.slot_index");
            if (candidate.Kind is "donate_community_center_item" or "donate_museum_item" or
                "donate_field_office_piece" or "place_machine_item" or "place_storage_item")
                return CandidateInt(candidate, "inventory_slot_index") ?? candidate.SlotIndex;
            if (candidate.Kind is "social_gift_current" or "quest_drop_box_donation" or "quest_npc_interaction")
                return CandidateInt(candidate, "slot_index");
            if (candidate.Kind == "crack_geode")
                return CandidateInt(candidate, "geode_slot_index");

            // These actions consume player inventory even when the first
            // mechanical step is only a walk to the shop or shipping bin.
            if (candidate.OptionId == CrabPotSupplyIdentity.OptionId &&
                candidate.Kind is "place_crab_pot" or "load_crab_pot_bait")
                return CandidateInt(candidate, "inventory_slot_index");
            if (candidate.OptionId is "economy.ship_items" or "economy.sell_items" &&
                candidate.Kind is "route_connector_tile" or "interact_endpoint" or "sell_shop_item")
                return CandidateInt(candidate, "continuation.slot_index") ?? candidate.SlotIndex;

            var playerInventoryTransfer = candidate.Kind == "transfer_inventory_item" &&
                CandidateParameter(candidate, "source_node_id").StartsWith("player:", StringComparison.Ordinal);
            if (candidate.Kind != "ship_inventory_item_to_bin" && !playerInventoryTransfer)
            {
                return null;
            }

            if (candidate.SlotIndex.HasValue)
            {
                return candidate.SlotIndex.Value;
            }

            var slotStr = CandidateParameter(candidate, "slot_index");
            return int.TryParse(slotStr, out var slotIndex) ? slotIndex : null;
        }

        private static AdditionalConsumedReservation[] MachineAdditionalConsumedItems(PolicyEventCandidatePrediction candidate)
        {
            if (candidate.Kind != "load_machine_input_tile")
            {
                return Array.Empty<AdditionalConsumedReservation>();
            }

            var consumed = ParseQuantityMap(ParseValue(candidate.ExpectedEffect, "machine_additional_consumed_items="));
            if (consumed.Count == 0)
            {
                return Array.Empty<AdditionalConsumedReservation>();
            }

            var available = ParseQuantityMap(ParseValue(candidate.ExpectedEffect, "machine_additional_consumed_available="));
            return consumed
                .Select(pair =>
                {
                    available.TryGetValue(pair.Key, out var availableCount);
                    return new AdditionalConsumedReservation(pair.Key, pair.Value, availableCount);
                })
                .ToArray();
        }

        private static Dictionary<string, int> ParseQuantityMap(string value)
        {
            var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(value))
            {
                return result;
            }

            foreach (var segment in value.Split(','))
            {
                var parts = segment.Split(':');
                if (parts.Length != 2 || string.IsNullOrWhiteSpace(parts[0]) || !int.TryParse(parts[1], out var amount))
                {
                    continue;
                }

                result[parts[0]] = result.TryGetValue(parts[0], out var current)
                    ? current + Math.Max(0, amount)
                    : Math.Max(0, amount);
            }

            return result;
        }

        private static int ShopSequenceBias(
            PolicyEventCandidatePrediction candidate,
            IReadOnlyDictionary<string, int> shopOpenRanks)
        {
            if (candidate.Kind == "interact_endpoint" && !string.IsNullOrWhiteSpace(candidate.ShopId))
            {
                return 0;
            }

            if (candidate.Kind == "buy_shop_item" &&
                !string.IsNullOrWhiteSpace(candidate.ShopId) &&
                shopOpenRanks.ContainsKey(candidate.ShopId))
            {
                return 1;
            }

            return 0;
        }

        private static void AppendWaitSteps(ICollection<SmallModelPlanStep> steps, PolicyEventCandidatePrediction candidate)
        {
            foreach (var step in WaitSteps(candidate))
            {
                steps.Add(step);
            }
        }

        private static IEnumerable<SmallModelPlanStep> WaitSteps(PolicyEventCandidatePrediction candidate,
            int? scheduledTicks = null, int? departAt = null)
        {
            var remaining = scheduledTicks ?? candidate.ScheduledWaitCost ?? 0;
            var index = 0;
            while (remaining > 0)
            {
                var ticks = Math.Min(MaxWaitTicksPerStep, remaining);
                var routeWaitUntilTime = departAt ?? BoundedRouteWaitUntilTime(candidate);
                var waitMaxSlices = routeWaitUntilTime.HasValue ? 3 : 1;
                yield return new SmallModelPlanStep
                {
                    StepId = StepId(candidate, "wait", index++),
                    Kind = "wait_ticks",
                    WaitTicks = ticks,
                    EstimatedMinutes = TicksToMinutes(ticks * waitMaxSlices),
                    Preconditions = new[]
                    {
                        "candidate_id:" + candidate.CandidateId,
                        "timeline_status:" + candidate.TimelineStatus
                    },
                    ExpectedEffects = new[] { "time_advances", "fresh_snapshot_replan_required=true" },
                    SafetyConstraints = new[] { "do_not_wait_with_danger_or_active_menu" },
                    FailurePolicy = new[] { "refresh_snapshot_and_replan" },
                    Parameters = RollingWaitParameters(
                        candidate,
                        routeWaitUntilTime,
                        waitMaxSlices)
                };
                remaining -= ticks;
            }
        }

        private static SmallModelActionParameter[] RollingWaitParameters(
            PolicyEventCandidatePrediction candidate,
            int? routeWaitUntilTime,
            int waitMaxSlices)
        {
            var parameters = ContinuationParameters(candidate).ToList();
            if (routeWaitUntilTime.HasValue)
            {
                parameters.Add(Parameter(
                    "route_wait_until_time",
                    routeWaitUntilTime.Value.ToString()));
                parameters.Add(Parameter(
                    "route_wait_max_slices",
                    waitMaxSlices.ToString()));
            }

            return parameters.ToArray();
        }

        private static int? BoundedRouteWaitUntilTime(
            PolicyEventCandidatePrediction candidate)
        {
            var routeWaitUntilTime = candidate.NextOpenTime ??
                candidate.EffectiveOpenTime;
            return string.Equals(
                    candidate.Kind,
                    "route_connector_tile",
                    StringComparison.Ordinal) &&
                routeWaitUntilTime is >= 600 and <= 2600 &&
                routeWaitUntilTime.Value % 10 == 0
                    ? routeWaitUntilTime
                    : null;
        }

        private static SmallModelActionParameter[] ContinuationParameters(PolicyEventCandidatePrediction candidate)
        {
            var names = new HashSet<string>(new[]
            {
                "continuation.option_id",
                "continuation.npc_name",
                "continuation.target_location",
                "continuation.slot_index",
                "continuation.qualified_item_id",
                "social_route.position_source",
                "social_route.future_schedule_projection",
                "social_continuation_dialogue_recovery",
                "profession_choice_id",
                "profession_choice_source",
                "continuation.movie_id",
                "continuation.movie_guest_name",
                "continuation.movie_concession_id",
                "continuation.movie_objective_key",
                "continuation.movie_friendship_effective",
                "continuation.movie_concession_friendship_effective"
            }, StringComparer.Ordinal);
            return candidate.Parameters
                .Where(parameter =>
                    parameter.Name.StartsWith(
                        "continuation.",
                        StringComparison.Ordinal) ||
                    names.Contains(parameter.Name))
                .ToArray();
        }

    }
}
