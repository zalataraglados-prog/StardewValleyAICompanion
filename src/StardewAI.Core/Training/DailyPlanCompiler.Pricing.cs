using System;
using System.Collections.Generic;
using System.Linq;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.OptionRegistry;

namespace StardewAI.Core.Training;

public sealed partial class DailyPlanCompiler
{
    // A rejected quote reports the cost at the failing gate. An accepted one
    // charges only this leg; the onward trip and return are admission checks.
    private readonly record struct CandidateQuote(SmallModelPlanStep[] Work, int Minutes, string? Block = null)
    {
        public int Energy { get; init; }
        public int ReserveMinutes { get; init; }
        public (int? Earliest, int Latest) Window { get; init; }
        public (int Currency, long Total)? Payment { get; init; }
        public bool Refresh { get; init; }
    }

    // The work array is newly lowered for this candidate. Reprice those steps
    // only; the accepted prefix, wallet and calendar stay unchanged on refusal.
    private sealed partial class CandidatePricing(SnapshotEnvelope? routeSnapshot,
        List<SmallModelPlanStep> steps, JointCalendarBudget? calendar, PlannedDayClose? close,
        IReadOnlyDictionary<int, long> shopSpending)
    {
        private readonly CandidateOptionAvailabilityEvaluator.ProjectedStandRoutes collectionRoutes = new();

        public CandidateQuote Evaluate(PolicyEventCandidatePrediction candidate, SmallModelPlanStep[] work,
            int minutes, int? remainingMinutes, int? remainingEnergy, bool deferred, int? departAt)
        {
            if (routeSnapshot is not null && work is [{ Kind: "water_crop" }] &&
                CropMaintenanceCapacityEvaluator.WateringToolBlockReason(routeSnapshot) is { } reason)
                return new([], minutes, reason);

            if (routeSnapshot is not null && work is [{ Kind: "fill_pet_bowl" } fill] &&
                !AdjacentWorkApproach.CanFollowWatering(routeSnapshot, steps, fill))
                return new([], minutes, "watering_can_recheck_required");

            var adjacent = work is [var action] && AdjacentWorkApproach.Applies(action) ||
                work is [{ Kind: "select_safe_item_slot" }, { Kind: "pet_interact" }];
            if (!TryPriceApproach(candidate, adjacent, ref work, ref minutes))
                return new([], minutes, "route_origin_recheck_required");

            var routeMinutes = calendar is not null && !deferred ? AdmissionRouteMinutes(candidate, minutes) : minutes;
            var tickets = 0;
            if (!deferred && candidate.OptionId == "social.watch_movie" &&
                CandidateInt(candidate, "continuation.movie_tickets_missing") is int missing && missing is 1 or 2)
                tickets = candidate.Kind == "buy_shop_item" ? missing - 1 : missing + 1;
            var required = (int)Math.Min(int.MaxValue, (long)routeMinutes + tickets);
            if (close is not null && remainingMinutes.HasValue && required <= remainingMinutes.Value)
            {
                var tail = close.Reserve(candidate, steps, work, deferred);
                if (!tail.HasValue) return new([], required, "planned_return_unverified");
                required += tail.Value;
            }
            if (remainingMinutes.HasValue && required > remainingMinutes.Value)
                return new([], required, "aggregate_time_budget_exceeded");

            var mineStone = !deferred && CandidateParameter(candidate, "execution_option_id") == "executor.mine_stone";
            var energy = Math.Max(0, PlannedCandidateEnergy(candidate));
            if (mineStone && candidate.EnergyCost < 0)
                return new([], minutes, "mine_stone_energy_cost_unavailable");
            if (remainingEnergy.HasValue && (energy > remainingEnergy.Value ||
                (mineStone || close is not null && energy > 0) && energy == remainingEnergy.Value))
                return new([], minutes, "aggregate_energy_budget_exceeded");

            var block = calendar?.BlockReason(candidate, minutes, deferred, departAt, routeMinutes);
            if (block is not null) return new([], routeMinutes, block);

            (int? Earliest, int Latest) window = default;
            if (close is not null)
            {
                var onward = routeMinutes - minutes;
                window = JointCalendarBudget.FirstFinishWindow(candidate, onward, deferred);
                if (!deferred && !close.AllowsSocialTrip(candidate, calendar!.ProjectedFinishMinute(routeMinutes),
                    onward, ref window))
                    return new([], routeMinutes, "projected_social_schedule_conflict");
            }

            // Planning hint only: the action compiler independently reads the live quote and ledger.
            if (!deferred && candidate.Kind == "buy_shop_item" && routeSnapshot is not null &&
                ShopBatchBlock(routeSnapshot, steps, work) is { } shopBlock)
                return new([], minutes, shopBlock);
            (int Currency, long Total)? payment = null;
            if (!deferred && candidate.Kind == "buy_shop_item" &&
                CandidateInt(candidate, "budget.shop_currency") is int currency &&
                CandidateInt(candidate, "budget.shop_available") is int limit)
            {
                long total = shopSpending.GetValueOrDefault(currency) + work
                    .Where(s => s.Kind == "buy_shop_item")
                    .Sum(s => (long)(SnapshotValueReader.ReadIntParameter(s.Parameters, "expected_unit_price") ?? 0));
                if (total > limit) return new([], minutes, "payment_currency_reserved");
                payment = (currency, total);
            }
            return new(work, minutes)
            {
                Energy = energy, ReserveMinutes = required - minutes, Window = window, Payment = payment,
                Refresh = deferred || adjacent && routeSnapshot is not null &&
                    AdjacentWorkApproach.RequiresRefresh(routeSnapshot, work[^1])
            };
        }

        private bool TryPriceApproach(PolicyEventCandidatePrediction candidate, bool adjacentWork,
            ref SmallModelPlanStep[] candidateSteps, ref int candidateMinutes)
        {
            if (routeSnapshot is null && candidateSteps is [{ Kind: "water_crop" } water] &&
                CandidateInt(candidate, WateringRefill.BeforeRefill) is int left)
            {
                // Without a snapshot only the first standalone quote has a known
                // origin. Stop before an unpriced mid-queue refill and request fresh state.
                if (steps.Count > 0 && steps.Count(s => s.Kind is "water_crop" or "fill_pet_bowl") >= left)
                    return false;
                if (left == 0)
                {
                    water.Parameters = candidate.Parameters.Where(p =>
                        p.Name.StartsWith("budget.watering_", StringComparison.Ordinal)).ToArray();
                    if (AdjacentWorkApproach.Read(water)?.RefillWalkTiles is null) return false;
                }
            }
            if (routeSnapshot is null) return true;
            if (steps.Count > 0 && !adjacentWork &&
                (!RebindStationaryApproach(routeSnapshot, steps, candidate, ref candidateSteps) ||
                 !RepriceEmbeddedApproach(routeSnapshot, steps, candidate, candidateSteps,
                     collectionRoutes, ref candidateMinutes)))
                return false;

            if ((adjacentWork ? candidateSteps[^1] : candidateSteps.FirstOrDefault()) is { } travel &&
                (adjacentWork || travel.Kind is "move_to_tile" or "traverse_connector" or "harvest_crop" or "collect_spawned_object") &&
                (steps.Count > 0 || travel.Kind != "traverse_connector"))
            {
                var originalMinutes = travel.EstimatedMinutes ?? TicksToMinutes(candidate.EstimatedTicks);
                var priced = adjacentWork
                    ? AdjacentWorkApproach.TryBudget(routeSnapshot, steps, travel,
                        travel.Kind == "water_crop" && CandidateInt(candidate, WateringRefill.Walk).HasValue
                            ? Execution.CropMaintenanceBudgetPolicy.WaterToolTicksPerTile : candidate.EstimatedTicks)
                    : travel.Kind is "harvest_crop" or "collect_spawned_object"
                    ? TryBudgetCollection(routeSnapshot, steps, travel, candidate, collectionRoutes)
                    : Execution.ActionQueueCompiler.TryBudgetTravel(routeSnapshot, steps, travel,
                        CandidateInt(candidate, "route_distance_tiles"),
                        candidateSteps is [_, { Kind: "clear_obstacle" }] &&
                        !CandidateInt(candidate, "teacher_route.movement_game_minutes").HasValue);
                if (!priced) return false;
                candidateMinutes += (travel.EstimatedMinutes ?? originalMinutes) - originalMinutes;
                if (travel.EstimatedMinutes == 0 && steps.Count > 0 &&
                    candidateSteps is [{ Kind: "move_to_tile" }, { Kind: "clear_obstacle" } swing] &&
                    PlanTileProjection.RouteOrigin(routeSnapshot, steps, travel.TargetLocation) is { } previous &&
                    previous.X == travel.TargetTileX && previous.Y == travel.TargetTileY)
                    candidateSteps = [swing];
            }
            return true;
        }
    }

    private static bool RequiresFreshContext(PolicyEventCandidatePrediction candidate, bool primary) =>
        candidate.OptionId == "social.watch_movie" ||
        candidate.Kind is "tailor_item" or "forge_item" ||
        candidate.Kind is "special_order_board_open" or "special_order_board_dialogue_advance" ||
        (candidate.OptionId == "inventory.transfer_item" &&
            !string.IsNullOrWhiteSpace(CandidateParameter(candidate, CandidateOptionAvailabilityEvaluator.MineSupply))) ||
        (primary && ChangesCrabPotPlan(candidate)) ||
        (candidate.Kind is "interact_endpoint" or "route_connector_tile" && CrabPotSupplyIdentity.Matches(candidate)) ||
        (candidate.Kind == "route_connector_tile" && candidate.OptionId == "mining.reach_depth" &&
            CandidateParameter(candidate, "grandpa_skull_key_ingress") == "true");
}
