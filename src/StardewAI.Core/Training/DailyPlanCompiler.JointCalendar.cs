using System;
using System.Collections.Generic;
using System.Linq;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.Infrastructure;

namespace StardewAI.Core.Training
{
    public sealed partial class DailyPlanCompiler
    {
        // Current requests have a bound snapshot. Older frozen requests and callers of the
        // scalar-budget overloads cannot infer inventory capacity from a state hash alone.
        public SmallModelPlanEnvelope CompileJointRequest(
            DailyPlanCompileRequest request, SnapshotEnvelope snapshot, int currentTime,
            int? availableMinutes, int? energyBudget, StardewAI.Contracts.Strategy.StrategyCommitmentLedger? plannedLedger = null,
            Strategy.StrategyCommitmentRead? currentRead = null)
        {
            if (!request.UseJointCalendar || request.PriorityStoryEventInterrupt ||
                string.IsNullOrWhiteSpace(request.StateHash) || request.StateHash != snapshot.StateHash)
                throw new ArgumentException("Joint plan requires its source snapshot.");
            var rows = request.RankedEventCandidates;
            var required = RequiredCandidateSet(rows, request.RequiredCandidateIds ?? Array.Empty<string>());
            var primary = request.PrimaryCandidateIds is null ? null : PrimaryCandidateSet(rows, request.PrimaryCandidateIds);
            var empty = DailyPlanResourceBudget.KnownEmptySlots(snapshot);
            var close = request.PlanDayClose ? new PlannedDayClose(snapshot, currentTime, plannedLedger) : null;
            if (close is not null)
            {
                var cap = PlannedDayClose.AvailableMinutes(currentTime, rows);
                availableMinutes = Math.Min(availableMinutes ?? cap, cap);
            }
            var comparison = request.CompareOptionalLocalWork && close is not null && primary is null &&
                required.Count == 0 && energyBudget.HasValue && availableMinutes.HasValue &&
                request.ExecutionMode == ExecutionTargetProfiles.TrainingSingleplayer &&
                StardewAI.Contracts.Goals.GrandpaEvaluationGoalDefinition.IsMaximumScoreGoal(request.GoalId)
                ? CompareLocalWork(rows, snapshot, close, plannedLedger, currentRead,
                    availableMinutes.Value, energyBudget.Value, empty) : null;
            var choices = plannedLedger is not null && rows.Any(c =>
                c.Parameters?.Any(p => p.Name == TeacherBundleTrade.Marker) == true)
                ? TeacherProductionTradeBudget.Create(snapshot, plannedLedger,
                    StorageExpansionDemandProjection.Evaluate(snapshot), currentRead)?.Choices : null;
            var refreshExtras = request.CompareOptionalLocalWork && close is not null && primary is { Count: > 0 } &&
                request.ExecutionMode == ExecutionTargetProfiles.TrainingSingleplayer;
            SmallModelPlanEnvelope Schedule(PolicyEventCandidatePrediction? preparation,
                PolicyEventCandidatePrediction? localWork = null, bool probePair = false,
                PolicyEventCandidatePrediction? quoteVisit = null) => CompileCore(
                quoteVisit is null ? rows : [localWork!, quoteVisit], request.StateHash,
                string.IsNullOrWhiteSpace(request.GoalId) ? "daily.closed_loop" : request.GoalId,
                string.IsNullOrWhiteSpace(request.ExecutionMode) ? ExecutionTargetProfiles.TrainingSingleplayer : request.ExecutionMode,
                request.MaxCandidates <= 0 ? 4 : request.MaxCandidates, availableMinutes, energyBudget,
                new JointCalendarBudget(currentTime), required,
                quoteVisit is null ? primary : new HashSet<string>(StringComparer.Ordinal) { quoteVisit.CandidateId },
                emptyInventorySlots: empty, storagePreparation: preparation, routeSnapshot: snapshot, localWork: localWork,
                close: close, comparison: comparison, refreshExtras: refreshExtras && !probePair,
                bundleChoices: choices, plannedLedger: plannedLedger);

            var original = Schedule(null);
            // A candidate limit of four can still produce just one deposit.
            // A suppressed sale may leave a gap in ranks. Require the unique
            // first remaining offer and revalidate both single-job calendars.
            if (comparison is not null && empty == 0 &&
                original.Steps is [{ Kind: "move_to_tile", EstimatedMinutes: int walk }, { Kind: "transfer_material" }] &&
                walk > 0 && rows.Where(IsBagRelease).Take(2).ToArray() is [var deposit] &&
                rows.All(row => row == deposit || row.Rank > deposit.Rank) &&
                SingleReservedJob(snapshot, original, deposit, SnapshotValueReader.ReadStateFieldString(snapshot, "player", "location_id")) &&
                IsWorkDeposit(snapshot, original, deposit) &&
                comparison.BeforeDeposit(deposit, walk) is { } work)
            {
                var alternative = Schedule(null, work);
                if (IsHomeboundWork(snapshot, alternative, work)) return alternative;
            }

            // An opening can displace a visit, but need not strand a person
            // already in the room. Reprice both from the new stand and keep
            // the detour only if the very same timed route is still admitted.
            if (refreshExtras && required.Count == 0 && primary is { Count: > 0 } &&
                original.GoalId == "goal.world_progress.complete_community_center" &&
                original.Steps is [{ Kind: "traverse_connector" }] &&
                original.CandidateAudit.Where(a => a.Decision == "accepted").ToArray() is [var tripAudit] &&
                primary.Contains(tripAudit.CandidateId) &&
                rows.Single(r => r.CandidateId == tripAudit.CandidateId) is { } opening &&
                CandidateParameter(opening, "continuation.lifecycle_stage") == "initial_unlock_pending")
            {
                foreach (var greeting in OrderedCandidates(rows).Where(row =>
                    row.Kind == "social_talk_current" && row.LocationId == opening.LocationId && Untimed(row) &&
                    row.AllowedNow == true && row.EnergyCost == 0 && !primary.Contains(row.CandidateId) &&
                    CandidateParameter(row, "expected_talked_to_today_before") == "false" &&
                    DailyGreeting.Target(row.OptionId, row.Kind, row.CandidateId,
                        row.Parameters.Select(p => (p.Name, p.Value))) is not null))
                {
                    var pair = Schedule(null, greeting);
                    if (pair.Steps is [.., { Kind: "social_interact" }, { Kind: "traverse_connector" }] &&
                        pair.CandidateAudit.Where(a => a.Decision == "accepted").ToArray() is [var talk, var trip] &&
                        talk.CandidateId == greeting.CandidateId && trip.CandidateId == opening.CandidateId)
                        return pair;
                }
            }

            if (refreshExtras && required.Count == 0 && primary is { Count: > 0 } &&
                original.GoalId == "goal.social.raise_friendships" &&
                original.Steps is [{ Kind: "traverse_connector" }] &&
                original.CandidateAudit.Where(a => a.Decision == "accepted").ToArray() is [var visit] &&
                primary.Contains(visit.CandidateId) && rows.Where(r => r.CandidateId == visit.CandidateId).Take(2).ToArray()
                    is [{ OptionId: "social.talk_npc", TimelineStatus: "ready_now" } departure])
            {
                // A missed shop visit need not rule out an earlier introduction on the same path.
                if (original.CandidateAudit is [{ Decision: "skipped", Reasons: ["aggregate_route_gate_window_missed"] } missed, ..] &&
                    primary.Contains(missed.CandidateId) &&
                    EntryGiftCapacity.AvailableIntroduction(snapshot) is { } route &&
                    EntryBeforeVisit(rows, missed.CandidateId, departure, route) is { } entry &&
                    !primary.Contains(entry.CandidateId))
                {
                    var trip = Schedule(null, entry);
                    if (SingleReservedJob(snapshot, trip, entry, departure.LocationId) &&
                        FitsEntryWindow(original, trip, route, currentTime)) return trip;
                }

                // Use the same outbound journey and its closing window for the comparison.
                // The second action is only a quote. Dispatch one job and reobserve.
                var prep = LocalQuestLetter(snapshot, rows, currentTime, beforeVisit: true) ??
                    FirstStorageBeforeVisit(snapshot, rows, departure, empty, plannedLedger, currentRead);
                if (prep is not null && !primary.Contains(prep.CandidateId))
                {
                    var releaseSlot = FullBagSlotRelease(prep);
                    var pair = Schedule(null, prep, probePair: true);
                    if (pair.Steps is [_, .., { Kind: "traverse_connector" }] &&
                        pair.CandidateAudit.Where(a => a.Decision == "accepted").ToArray() is [var first, var second] &&
                        first.CandidateId == prep.CandidateId &&
                        (second.CandidateId == visit.CandidateId ||
                         prep.OptionId != "mail.process_letter" && !releaseSlot &&
                         primary.Contains(second.CandidateId) &&
                         rows.Where(r => r.CandidateId == second.CandidateId).Take(2).ToArray() is [var other] &&
                         FeasibleVisitQuote(departure, other, prep, original, pair,
                             firstStorageTrip: empty == 1 && MatchingToolTrip(snapshot, rows, departure))))
                    {
                        var preparedVisit = Schedule(null, prep);
                        if (SingleReservedJob(snapshot, preparedVisit, prep, departure.LocationId) &&
                            (!releaseSlot || IsWorkDeposit(snapshot, preparedVisit, prep)))
                            return preparedVisit;
                    }
                }
                if (prep is null && empty is int free && availableMinutes.HasValue && energyBudget.HasValue &&
                    original.Steps[0].EstimatedMinutes is int direct &&
                    PickupBeforeVisit(snapshot, rows, primary, departure, free, direct, plannedLedger, currentRead,
                        row => Schedule(null, row, probePair: true, quoteVisit: departure)) is { } pickup)
                {
                    var single = Schedule(null, pickup);
                    if (SingleReservedJob(snapshot, single, pickup, departure.LocationId)) return single;
                }
            }
            if (request.CompareWorkBeforeSocialGate && refreshExtras && required.Count == 0 &&
                primary is { Count: > 0 } && plannedLedger is not null && empty is >= 0 &&
                availableMinutes is int minutes && energyBudget is int energy &&
                original.GoalId == "goal.social.raise_friendships" &&
                original.Steps is [{ Kind: "traverse_connector" } directTrip] &&
                original.CandidateAudit.Where(a => a.Decision == "accepted").ToArray() is [var chosen] &&
                primary.Contains(chosen.CandidateId) &&
                rows.Where(r => r.CandidateId == chosen.CandidateId).Take(2).ToArray() is [var visitRow] &&
                WorkBeforeSocialGate(snapshot, rows, primary, visitRow, directTrip, currentTime,
                    minutes, energy, empty.Value, close!, plannedLedger, currentRead,
                    row => Schedule(null, row, probePair: true, quoteVisit: visitRow)) is { } review)
            {
                var single = Schedule(null, review.Job);
                if (SingleReservedJob(snapshot, single, review.Job, visitRow.LocationId) &&
                    BoundSocialGateWork(single, review.FinishBy, currentTime))
                {
                    single.CandidateAudit.Single(a => a.Decision == "accepted").Reasons =
                        ["fits_aggregate_budget", SocialGateWork];
                    return single;
                }
            }
            if (required.Count != 0 || primary is not { Count: > 0 } ||
                original.ExecutionMode != ExecutionTargetProfiles.TrainingSingleplayer ||
                original.GoalId != "goal.economy.earn_money")
                return original;

            if (request.CompareLocalWorkBeforeShipping && empty > 0 && availableMinutes.HasValue && energyBudget.HasValue)
            {
                // The reverse-order proof needs the old two-job counterfactual.
                // Never dispatch that probe, even when the reversal fails.
                var baseline = refreshExtras &&
                    original.Steps is [{ Kind: "move_to_tile" }, { Kind: "ship_inventory_item_to_bin" }] &&
                    original.CandidateAudit.Any(a => a.Reasons.Contains("optional_local_recheck_after_work")) &&
                    rows.Any(r => primary.Contains(r.CandidateId) && r.AvailableStack > 1)
                    ? Schedule(null, probePair: true) : original;
                if (LocalWorkBeforeShipping(snapshot, rows, baseline, primary) is { } local)
                {
                    var alternative = Schedule(null, local);
                    if (PreservesPairAndSavesTime(baseline, alternative)) return alternative;
                }
            }
            if (empty != 0 ||
                StorageBeforeShipping(snapshot, rows, original, primary, currentTime) is not { } preparation)
                return original;

            var prepared = Schedule(preparation);
            return prepared.CandidateAudit.Any(a => a.CandidateId == preparation.CandidateId && a.Decision == "accepted")
                ? prepared : original;
        }

        public SmallModelPlanEnvelope CompileWithJointCalendar(
            IEnumerable<PolicyEventCandidatePrediction> candidates,
            string stateHash,
            int currentTime,
            string goalId = "daily.closed_loop",
            string executionMode = "training_singleplayer",
            int maxCandidates = 4,
            int? availableMinutes = null,
            int? energyBudget = null)
            => CompileCore(candidates, stateHash, goalId, executionMode, maxCandidates, availableMinutes, energyBudget,
                new JointCalendarBudget(currentTime));

        public SmallModelPlanEnvelope CompileWithJointCalendar(
            IEnumerable<PolicyEventCandidatePrediction> candidates,
            string stateHash,
            int currentTime,
            IReadOnlyCollection<string> requiredCandidateIds,
            string goalId = "daily.closed_loop",
            string executionMode = "training_singleplayer",
            int maxCandidates = 4,
            int? availableMinutes = null,
            int? energyBudget = null)
        {
            var rows = candidates.ToArray();
            var required = RequiredCandidateSet(rows, requiredCandidateIds);
            return CompileCore(rows, stateHash, goalId, executionMode, maxCandidates, availableMinutes, energyBudget,
                new JointCalendarBudget(currentTime), required);
        }

        private static HashSet<string> RequiredCandidateSet(PolicyEventCandidatePrediction[] rows,
            IReadOnlyCollection<string> requiredCandidateIds)
        {
            var required = new HashSet<string>(requiredCandidateIds, StringComparer.Ordinal);
            if (required.Count != requiredCandidateIds.Count || required.Any(string.IsNullOrWhiteSpace) ||
                required.Any(id => rows.Count(row => row.CandidateId == id) != 1 ||
                    rows.Single(row => row.CandidateId == id).TimelineStatus == "blocked"))
                throw new ArgumentException("Required candidate IDs must name distinct, uniquely materialized unblocked candidates.");
            return required;
        }

        private static int AdmissionRouteMinutes(PolicyEventCandidatePrediction candidate, int first)
        {
            if (candidate.Kind != "route_connector_tile" || candidate.OptionId == "recovery.stabilize_day")
                return first;
            var suffix = ConnectorRouteExecutionBudgetPolicy.UnpaidMinutes(candidate.Parameters);
            var projected = (int)Math.Min(int.MaxValue, (long)first + suffix);
            // The fishing window already prices the whole route plus its terminal reserve.
            return Math.Max(projected, CandidateInt(candidate, "master_angler_time_budget_required_minutes") ?? 0);
        }

        private sealed class JointCalendarBudget
        {
            private readonly int sourceTime;
            private int elapsedMinutes;

            internal JointCalendarBudget(int sourceTime)
            {
                if (!ValidClock(sourceTime) || sourceTime < 600)
                    throw new ArgumentOutOfRangeException(nameof(sourceTime));
                this.sourceTime = sourceTime;
            }

            internal int RemainingWaitTicks(PolicyEventCandidatePrediction candidate, int? departAt = null)
            {
                var original = candidate.ScheduledWaitCost ?? 0;
                var opens = departAt ?? candidate.ScheduledStartTime ?? candidate.NextOpenTime ?? candidate.EffectiveOpenTime;
                if (candidate.TimelineStatus != "deferred" || !opens.HasValue || !ValidClock(opens.Value))
                    return original;
                var start = GameClockBudgetPolicy.AddClockMinutes(sourceTime, elapsedMinutes);
                var remaining = Math.Max(0, GameClockBudgetPolicy.ClockMinutesBetween(start, opens.Value));
                // Scheduler wait cost uses legacy units; this explicit calendar emits native runtime updates.
                return checked(remaining * GameClockBudgetPolicy.RuntimeUpdatesPerSecond *
                    GameClockBudgetPolicy.RealMillisecondsPerGameMinute / 1000);
            }

            internal string? BlockReason(PolicyEventCandidatePrediction candidate, int minutes, bool rollingWait,
                int? departAt = null, int? routeMinutes = null)
            {
                var start = GameClockBudgetPolicy.AddClockMinutes(sourceTime, elapsedMinutes);
                var finish = GameClockBudgetPolicy.AddClockMinutes(start, minutes);
                if (finish > GameClockBudgetPolicy.DayEndTime) return "aggregate_calendar_day_end_exceeded";
                var opens = candidate.TimelineStatus == "deferred"
                    ? candidate.ScheduledStartTime ?? candidate.NextOpenTime ?? candidate.EffectiveOpenTime : candidate.EffectiveOpenTime;
                if (opens.HasValue && !ValidClock(opens.Value) ||
                    candidate.ClosesAt.HasValue && !ValidClock(candidate.ClosesAt.Value))
                    return "aggregate_calendar_window_invalid";
                // A bounded wait observes a new source; it does not execute the deferred interaction.
                if (rollingWait) return null;
                if (candidate.Kind == "route_connector_tile")
                {
                    var at = GameClockBudgetPolicy.ClockMinutesBetween(0, finish);
                    if (at < CandidateInt(candidate, ConnectorRouteExecutionBudgetPolicy.EarliestGateFinish) ||
                        at > CandidateInt(candidate, ConnectorRouteExecutionBudgetPolicy.LatestGateFinish))
                        return "aggregate_route_gate_window_missed";
                }
                if (opens.HasValue && start < (departAt ?? opens.Value))
                    return "aggregate_calendar_window_not_open";
                if (candidate.ClosesAt.HasValue && finish > candidate.ClosesAt.Value)
                    return "aggregate_calendar_window_missed";
                if (routeMinutes is not int trip || trip <= minutes) return null;
                if (trip > GameClockBudgetPolicy.ClockMinutesBetween(start, GameClockBudgetPolicy.DayEndTime))
                    return "aggregate_calendar_day_end_exceeded";
                // A gate on the first map only needs to be crossed by its own deadline.
                // A destination service must still be open after the remaining transit.
                var destinationClose = DestinationClose(candidate);
                if (destinationClose.HasValue && !ValidClock(destinationClose.Value))
                    return "aggregate_calendar_window_invalid";
                return destinationClose.HasValue && trip > GameClockBudgetPolicy.ClockMinutesBetween(start, destinationClose.Value)
                    ? "aggregate_calendar_window_missed" : null;
            }

            private static int? DestinationClose(PolicyEventCandidatePrediction candidate) =>
                CandidateInt(candidate, ConnectorRouteExecutionBudgetPolicy.ServiceClosesAt) ??
                (candidate.ClosesAt != CandidateInt(candidate, ConnectorRouteExecutionBudgetPolicy.FirstClosesAt)
                    ? candidate.ClosesAt : null);

            internal int ProjectedFinishMinute(int minutes) =>
                GameClockBudgetPolicy.ClockMinutesBetween(0, sourceTime) + elapsedMinutes + minutes;

            internal static (int? Earliest, int Latest) FirstFinishWindow(
                PolicyEventCandidatePrediction row, int onward, bool rollingWait)
            {
                var route = !rollingWait && row.Kind == "route_connector_tile";
                var cutoff = GameClockBudgetPolicy.ClockMinutesBetween(0, rollingWait
                    ? GameClockBudgetPolicy.DayEndTime : row.ClosesAt ?? GameClockBudgetPolicy.DayEndTime);
                if (route && CandidateInt(row, ConnectorRouteExecutionBudgetPolicy.LatestGateFinish) is int gate)
                    cutoff = Math.Min(cutoff, gate);
                if (!rollingWait && onward > 0 && DestinationClose(row) is int service)
                    cutoff = Math.Min(cutoff, GameClockBudgetPolicy.ClockMinutesBetween(0, service) - onward);
                return (route ? CandidateInt(row, ConnectorRouteExecutionBudgetPolicy.EarliestGateFinish) : null, cutoff);
            }

            internal SmallModelPlanStep Annotate(SmallModelPlanStep step, int candidateMinutes)
            {
                var start = GameClockBudgetPolicy.AddClockMinutes(sourceTime, elapsedMinutes);
                step.Parameters = step.Parameters.Concat(new[]
                {
                    Parameter("budget.candidate_start_time", start.ToString()),
                    Parameter("budget.candidate_end_time", GameClockBudgetPolicy.AddClockMinutes(start, candidateMinutes).ToString())
                }).ToArray();
                step.SafetyConstraints = step.SafetyConstraints.Concat(new[] { "daily_plan_joint_calendar_checked" }).ToArray();
                return step;
            }

            internal void Accept(int minutes) => elapsedMinutes = checked(elapsedMinutes + minutes);
            private static bool ValidClock(int time) => time >= 0 && time <= GameClockBudgetPolicy.DayEndTime && time % 100 < 60;
        }
    }
}
