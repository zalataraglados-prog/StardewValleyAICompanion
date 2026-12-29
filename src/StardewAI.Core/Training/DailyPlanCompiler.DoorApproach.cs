using System;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;

namespace StardewAI.Core.Training;

public sealed partial class DailyPlanCompiler
{
    private sealed partial class CandidatePricing
    {
        // Only replace the first bounded wait of an already selected visit.
        // At the stand the actor must observe the door and find the NPC again.
        internal CandidateQuote? ApproachBeforeOpening(PolicyEventCandidatePrediction row,
            int? remainingMinutes, int? remainingEnergy)
        {
            if (routeSnapshot is null || calendar is null || close is null || remainingMinutes is not int left ||
                row.Kind != "route_connector_tile" || row.OptionId is not ("social.talk_npc" or "social.gift_npc") ||
                row.GateReasons is not ["route_gate_not_open_yet"] || row.BlockReasons is not ["connector_gate_closed"] ||
                row.AllowedToday != true || row.NextOpenTime is not int open || row.ClosesAt is not int end ||
                row.ScheduledStartTime != open || row.EffectiveOpenTime != open || end <= open ||
                row.TileX is not int x || row.TileY is not int y ||
                CandidateParameter(row, "connector_kind") != "locked_door_warp" ||
                CandidateParameter(row, "continuation.option_id") != row.OptionId ||
                CandidateParameter(row, "continuation.npc_name") is not { Length: > 0 } npc ||
                CandidateParameter(row, "npc_name") != npc ||
                CandidateParameter(row, "continuation.target_location") is not { Length: > 0 } target ||
                CandidateParameter(row, "expected_target_location") != target ||
                CandidateParameter(row, "social_route.position_source") != "npcs.social_interaction.current_loaded_instance" ||
                CandidateInt(row, "social_route.remaining_connector_count") != 1 ||
                CandidateInt(row, "expected_arrival_tile_x") is not int ax ||
                CandidateInt(row, "expected_arrival_tile_y") is not int ay ||
                CandidateOptionAvailabilityEvaluator.TimedDoorStand(routeSnapshot, row.LocationId, x, y,
                    target, ax, ay, open, end) is not { } stand) return null;

            // The old waiting plan can reserve a fallback for sparse remote maps.
            // A discretionary walk needs a known return from both sides of this door.
            if (!close.HomeMinutes(row.LocationId, (stand.X, stand.Y)).HasValue ||
                !close.HomeMinutes(target, (ax, ay)).HasValue) return null;

            var walk = ConnectorRouteExecutionBudgetPolicy.WalkMinutes(stand.Tiles);
            var step = new SmallModelPlanStep
            {
                StepId = StepId(row, "approach_timed_door", 0), Kind = "move_to_tile",
                TargetLocation = row.LocationId, TargetTileX = stand.X, TargetTileY = stand.Y,
                Parameters = ContinuationParameters(row), EstimatedMinutes = walk,
                Preconditions = ["candidate_id:" + row.CandidateId],
                ExpectedEffects = [$"player.tile={stand.X},{stand.Y}"],
                SafetyConstraints = ["collision_checked_by_action_queue_compiler"]
            };
            var move = Evaluate(row, [step], walk, left, remainingEnergy, true, null);
            if (move.Block is not null) return null;

            // Independently price entry at opening, any remaining walk, the visit
            // and its return. Only the current movement is actually dispatched.
            var untilOpen = GameClockBudgetPolicy.ClockMinutesBetween(0, open) - calendar.ProjectedFinishMinute(0);
            if (untilOpen <= 0 || untilOpen >= left) return null;
            var passage = TicksToMinutes(ConnectorRouteExecutionBudgetPolicy.EstimatedTicks(0));
            var fromOpen = new CandidatePricing(routeSnapshot, steps, new JointCalendarBudget(open), close, shopSpending);
            var visit = fromOpen.Evaluate(row, [], Math.Max(0, move.Minutes - untilOpen) + passage,
                left - untilOpen, remainingEnergy, false, null);
            return visit.Block is null ? move : null;
        }
    }
}
