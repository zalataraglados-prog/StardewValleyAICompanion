using System;
using System.Collections.Generic;
using System.Linq;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Contracts.Training;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Strategy;

namespace StardewAI.Core.Training
{
    public sealed partial class DailyPlanCompiler
    {
        private const int MaxWaitTicksPerStep = 600;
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
            PlannedDayClose? close = null, LocalComparison? comparison = null, bool refreshExtras = false,
            TeacherBundleChoices? bundleChoices = null, StrategyCommitmentLedger? plannedLedger = null)
        {
            var steps = new List<SmallModelPlanStep>();
            var audit = new List<SmallModelPlanCandidateAudit>();
            var remainingMinutes = availableMinutes;
            var remainingEnergy = energyBudget;
            var reservedCatchSlots = 0;
            var pickups = new PickupCapacity();
            var selected = 0;
            var rollingHorizonReplanBarrierAccepted = false;
            var localGreetingAccepted = false;
            var recheckLocalGreeting = false;
            var maxAcceptedCandidates = Math.Max(1, maxCandidates);
            var reservedTargets = new HashSet<string>(StringComparer.Ordinal);
            var materials = new MaterialReservations(bundleChoices, routeSnapshot, plannedLedger);
            var shopSpending = new Dictionary<int, long>();
            var pricing = new CandidatePricing(routeSnapshot, steps, calendar, close, shopSpending);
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
                        steps.LastOrDefault() is { Kind: "water_crop" } last &&
                        AdjacentWorkApproach.Read(last) is { End: null, RefillWalkTiles: not null }
                            ? ["rolling_horizon_fresh_replan_barrier", "route_origin_recheck_required"]
                            : new[] { "rolling_horizon_fresh_replan_barrier" },
                        candidateMinutes,
                        remainingMinutes,
                        remainingMinutes,
                        remainingEnergy,
                        remainingEnergy));
                    continue;
                }
                if (comparison is not null && (comparison.NoSpace.Contains(candidate) || comparison.Deferred.Contains(candidate)))
                {
                    var reason = comparison.NoSpace.Contains(candidate) ? "optional_local_yield_no_space" : "optional_local_detour_deferred";
                    audit.Add(CandidateAudit(candidate, "skipped", [reason],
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
                // A previous conversation can move the start beyond the next
                // contact's quoted walk. Rebind from the actual new tile before
                // committing to a lower-ranked, untimed trip out of this map.
                var ordinaryGreeting = refreshExtras && goalId == "goal.social.raise_friendships" &&
                    candidate.OptionId == "social.talk_npc" && !RequiredOrPrerequisite(candidate) &&
                    primaryCandidates?.Contains(candidate.CandidateId) == true && Untimed(candidate);
                var localGreeting = ordinaryGreeting && candidate.Kind == "social_talk_current";
                if (recheckLocalGreeting && ordinaryGreeting && departure.HasValue &&
                    !CandidateInt(candidate, StardewAI.Core.Execution.ConnectorRouteExecutionBudgetPolicy.LatestGateFinish).HasValue)
                {
                    // Finish the current prefix. Substituting a lower-ranked
                    // exit here would still leave before the promised recheck.
                    rollingHorizonReplanBarrierAccepted = true;
                    audit.Add(CandidateAudit(candidate, "skipped", ["local_greeting_recheck_before_departure"],
                        candidateMinutes, remainingMinutes, remainingMinutes, remainingEnergy, remainingEnergy));
                    continue;
                }
                var sharedDonation = candidate.Kind == "donate_community_center_item" &&
                    !string.IsNullOrEmpty(CandidateParameter(candidate, TeacherBundleChoices.DonationMarker));
                if (sharedDonation && steps.Count > 0)
                {
                    audit.Add(CandidateAudit(candidate, "skipped", ["shared_bundle_donation_fresh_snapshot_required"],
                        candidateMinutes, remainingMinutes, remainingMinutes, remainingEnergy, remainingEnergy));
                    continue;
                }
                var localPlant = candidate.Kind == "plant_seed_tile" &&
                    !string.IsNullOrEmpty(CandidateParameter(candidate, LocalPlantingSupply.Marker));
                if (localPlant && steps.Count > 0)
                {
                    audit.Add(CandidateAudit(candidate, "skipped", new[] { "local_planting_recheck_after_prior_work" },
                        candidateMinutes, remainingMinutes, remainingMinutes, remainingEnergy, remainingEnergy));
                    continue;
                }
                // Forecast room only when the calendar has priced the same
                // departure. This is not general permission to unload a bag.
                if (candidate != localWork && candidate.Kind == "transfer_inventory_item" &&
                    CandidateParameter(candidate, CandidateOptionAvailabilityEvaluator.TeacherStorage) ==
                        CandidateOptionAvailabilityEvaluator.EntryWorkSlot)
                {
                    audit.Add(CandidateAudit(candidate, "skipped", ["entry_work_slot_needs_matching_trip"],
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
                var optionalWork = !RequiredOrPrerequisite(candidate) && primaryScheduled;
                if (optionalWork)
                {
                    // A catch may fill a new stack. Recheck optional pickups and exits after the
                    // last known slot is at risk, without predicting the catch or crediting a sale.
                    if (emptyInventorySlots is > 0 && reservedCatchSlots > 0 &&
                        reservedCatchSlots + pickups.NewSlots >= emptyInventorySlots &&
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

                var use = materials.Project(candidate);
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

                // The comparison alone reserves the next mailbox interaction.
                // The actual walk ends at a fresh snapshot and earns no quest.
                if (!refreshExtras && candidate == localWork && candidate.Kind == "mailbox_approach")
                    candidateMinutes += MailboxOpenMinutes;
                var quote = pricing.Evaluate(candidate, candidateSteps, candidateMinutes,
                    remainingMinutes, remainingEnergy, rollingDeferred, departAt);
                if (quote.Block is "payment_currency_reserved" or "shop_batch_stock_exhausted" or "shop_batch_inventory_full" &&
                    candidateSteps is [{ Kind: "buy_shop_item" } root, { Kind: "buy_shop_item" } extra, { Kind: "close_menu" } cleanup] &&
                    SnapshotValueReader.ReadParameter(extra.Parameters, "visit.dependency") == "first_use")
                {
                    // An earlier order can leave room for the primary purchase alone.
                    quote = pricing.Evaluate(candidate, [root, cleanup], candidateMinutes - extra.EstimatedMinutes!.Value,
                        remainingMinutes, remainingEnergy, rollingDeferred, departAt);
                }
                if (quote.Block is { } block)
                {
                    if (localGreetingAccepted && localGreeting && block == "route_origin_recheck_required")
                        recheckLocalGreeting = true;
                    audit.Add(CandidateAudit(candidate, "skipped", [block], quote.Minutes,
                        remainingMinutes, remainingMinutes, remainingEnergy, remainingEnergy));
                    continue;
                }

                var approachingDoor = false;
                if (rollingDeferred && steps.Count == 0 && orderedCandidates.Length == 1 && departAt is null &&
                    pricing.ApproachBeforeOpening(candidate, remainingMinutes, remainingEnergy) is { } approach)
                {
                    quote = approach;
                    waitSteps = [];
                    approachingDoor = true;
                }

                var pickup = emptyInventorySlots.HasValue && routeSnapshot is not null
                    ? pickups.Project(routeSnapshot, quote.Work) : null;
                // A required harvest must also fit its full projected quantity. Never
                // mark a smaller harvest (and its different XP) as the accepted action.
                var pickupOverflow = pickup?.RequiredSlots > emptyInventorySlots;
                var catchRisk = optionalWork && reservedCatchSlots > 0 &&
                    pickup?.RequiredSlots + reservedCatchSlots > emptyInventorySlots;
                var lastSlotUsed = optionalWork && pickups.NewSlots > 0 && pickups.NewSlots >= emptyInventorySlots &&
                    quote.Work.Any(s => s.Kind == "catch_fish");
                if (pickupOverflow || catchRisk || lastSlotUsed)
                {
                    var reason = catchRisk && !pickupOverflow ? "inventory_recheck_after_catch" : "inventory_recheck_after_pickup";
                    audit.Add(CandidateAudit(candidate, "skipped", [reason],
                        quote.Minutes, remainingMinutes, remainingMinutes, remainingEnergy, remainingEnergy));
                    continue;
                }

                candidateMinutes = quote.Minutes;
                var primary = primaryCandidates?.Contains(candidate.CandidateId) == true;
                var refresh = quote.Refresh || comparison?.Reasons.ContainsKey(candidate) == true ||
                    sharedDonation ||
                    (localWork is not null && primary) || localPlant ||
                    (storageSupport && (candidate != localWork || refreshExtras)) ||
                    (refreshExtras && candidate == localWork && goalId == "goal.social.raise_friendships") ||
                    candidate == sharedDeparture || departAt.HasValue || RequiresFreshContext(candidate, primary);
                var nextRemainingMinutes = remainingMinutes.HasValue ? Math.Max(0, remainingMinutes.Value - candidateMinutes) : (int?)null;
                var nextRemainingEnergy = remainingEnergy.HasValue ? Math.Max(0, remainingEnergy.Value - quote.Energy) : (int?)null;
                var acceptedSteps = waitSteps
                    .Concat(quote.Work)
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
                    PlannedDayClose.Stamp(acceptedSteps, quote.ReserveMinutes, candidateMinutes,
                        PlannedDayClose.IsHomeAction(candidate), quote.Window);
                // A resumed objective can select the retry itself as today's primary step.
                // Mechanical refreshes of an existing lease still belong to the original selection.
                if (primary && candidate.Kind == "social_continuation_retry_wait" &&
                    acceptedSteps is [{ Kind: "wait_ticks" } retry])
                    retry.Preconditions = retry.Preconditions.Append("candidate_id:" + candidate.CandidateId).ToArray();
                if (acceptedSteps is [{ Kind: "buy_shop_item" } buy, { Kind: "close_menu" }] &&
                    candidate.OptionId == "economy.buy_supplies" &&
                    (pendingRequired.Contains(candidate.CandidateId) ||
                     primaryCandidates?.Count == 1 && primaryCandidates.Contains(candidate.CandidateId)))
                    buy.Parameters = buy.Parameters.Append(Parameter("visit.explicit_order", "true")).ToArray();
                if (SharesTransferStand(steps.LastOrDefault(), acceptedSteps))
                    acceptedSteps = acceptedSteps[1..];
                steps.AddRange(acceptedSteps);
                localGreetingAccepted |= localGreeting;
                if (departure is { } hop)
                {
                    departures.Add(hop);
                    arrivalMap = hop.Destination;
                }
                audit.Add(CandidateAudit(
                    candidate,
                    "accepted",
                    comparison?.AcceptedReasons(candidate) is { } localReasons
                        ? localReasons
                    : candidate == storagePreparation
                        ? new[] { "fits_aggregate_budget", candidate.Kind == "transfer_inventory_item"
                            ? "in_place_deposit_before_shipping_replan" : "in_place_storage_before_shipping_replan" }
                    : candidate == localWork && candidate.Kind == "social_talk_current"
                        ? new[] { "fits_aggregate_budget", "local_greeting_before_timed_entry" }
                    : candidate == localWork && candidate.OptionId == "mail.process_letter"
                        ? new[] { "fits_aggregate_budget", "event_quest_mail_before_visit_replan" }
                    : candidate == localWork && candidate.OptionId == "quest.advance" && goalId == "goal.social.raise_friendships"
                        ? new[] { "fits_aggregate_budget", "entry_event_before_visit_replan" }
                    : candidate == localWork && goalId == "goal.social.raise_friendships" && candidate.Kind == "collect_spawned_object"
                        ? new[] { "fits_aggregate_budget", "needed_pickup_before_visit_replan" }
                    : candidate == localWork && goalId == "goal.social.raise_friendships" && FullBagSlotRelease(candidate)
                        ? new[] { "fits_aggregate_budget", "full_bag_before_visit_replan" }
                    : candidate == localWork && goalId == "goal.social.raise_friendships"
                        ? new[] { "fits_aggregate_budget", candidate.Kind == "transfer_inventory_item"
                            ? "entry_work_slot_before_visit_replan" : "first_storage_before_visit_replan" }
                    : candidate == localWork
                        ? new[] { "fits_aggregate_budget", "shorter_local_work_before_same_shipment" }
                    : candidate == sharedDeparture
                        ? new[] { "fits_aggregate_budget", "shared_route_before_primary_opening" }
                        : approachingDoor
                            ? new[] { "fits_aggregate_budget", "approach_closed_door_then_refresh_snapshot" }
                        : rollingDeferred
                            ? new[] { "fits_aggregate_budget", "rolling_horizon_wait_then_refresh_snapshot" }
                            : new[] { "fits_aggregate_budget" },
                    candidateMinutes,
                    remainingMinutes,
                    nextRemainingMinutes,
                    remainingEnergy,
                    nextRemainingEnergy));
                remainingMinutes = nextRemainingMinutes;
                remainingEnergy = nextRemainingEnergy;
                if (quote.Payment is { } payment) shopSpending[payment.Currency] = payment.Total;
                if (!rollingDeferred)
                {
                    if (emptyInventorySlots is > 0)
                        reservedCatchSlots += acceptedSteps.Count(step => step.Kind == "catch_fish");
                    if (pickup.HasValue) pickups.Accept(pickup.Value);
                    materials.Accept(use);
                    ReserveCandidate(candidate, reservedTargets, reservedDebrisTargets, reservedDecisionGroups);
                    pendingRequired.Remove(candidate.CandidateId);
                }
                rollingHorizonReplanBarrierAccepted = refresh;
                calendar?.Accept(candidateMinutes);
                if (primary) primaryScheduled = true;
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
                CandidateEnergyCost = PlannedCandidateEnergy(candidate),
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
                Parameter("budget.candidate_energy_cost", PlannedCandidateEnergy(candidate).ToString())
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
            if (CandidateDecisionGroups(candidate).Any(reservedDecisionGroups.Contains))
            {
                reasons.Add("daily_plan_mutually_exclusive_decision_already_reserved");
            }
            var target = SingleUseTargetKey(candidate);
            if (!string.IsNullOrWhiteSpace(target) && reservedTargets.Contains(target))
            {
                reasons.Add("daily_plan_target_tile_already_reserved");
            }

            materials.Check(candidate, use, reasons);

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
            foreach (var group in CandidateDecisionGroups(candidate))
                reservedDecisionGroups.Add(group);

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

        private static IEnumerable<string> CandidateDecisionGroups(PolicyEventCandidatePrediction candidate)
        {
            if (candidate.OptionId == "quest.advance" && CandidateParameter(candidate, "quest_next_action") == "greet_npcs")
            {
                // All alternatives refer to the same pre-contact progress and remaining list.
                yield return "quest_greeting:" + CandidateParameter(candidate, "quest_candidate_id");
            }
            if (candidate.Kind == "choose_profession")
                yield return "active_level_up_profession_choice";
            if (candidate.OptionId is "social.talk_npc" or "quest.advance" &&
                DailyGreeting.Target(candidate.OptionId, candidate.Kind, candidate.CandidateId,
                    candidate.Parameters.Select(p => (p.Name, p.Value))) is { } npc)
                yield return "daily_greeting:" + npc;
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

            // The index identifies a single group in this snapshot, not one stack per tile.
            return candidate.LocationId + "|" + debrisIndex;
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
            if (candidate.Kind is "social_gift_current" or "quest_drop_box_donation" or "quest_npc_interaction" or "read_inventory_book")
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
                Infrastructure.BoundContactDialogue.ParameterName,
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
