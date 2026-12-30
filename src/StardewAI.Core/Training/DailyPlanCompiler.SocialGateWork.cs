using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.Strategy;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Training;

public sealed partial class DailyPlanCompiler
{
    public const string SocialGateWork = "production_before_social_gate_replan";

    // Reprice the same trip, not a different contact or an assumed future
    // interaction. The latter part of this quote is never sent to the executor.
    private static (PolicyEventCandidatePrediction Job, int FinishBy)? WorkBeforeSocialGate(
        SnapshotEnvelope snapshot, PolicyEventCandidatePrediction[] rows, ISet<string> primary,
        PolicyEventCandidatePrediction visit, SmallModelPlanStep direct, int clock, int minutes, int energy,
        int free, PlannedDayClose close, StrategyCommitmentLedger ledger, StrategyCommitmentRead? read,
        Func<PolicyEventCandidatePrediction, SmallModelPlanEnvelope> quote)
    {
        if (ledger.SourceStateHash != snapshot.StateHash ||
            ledger.PreparedInventoryConsumption is not null || ledger.PreparedMaterialTransfer is not null ||
            visit.OptionId is not ("social.talk_npc" or "social.gift_npc") || !Untimed(visit) ||
            visit.AllowedNow != true || visit.AllowedToday != true || visit.EnergyCost != 0 ||
            ResolvedDeparture(visit) is not { Kind: "warp" } hop ||
            hop.Source != ReadStateFieldString(snapshot, "player", "location_id") ||
            CandidateParameter(visit, "grandpa_binding_rule_id") != "grandpa.direct.raise_friendships" ||
            CandidateParameter(visit, "grandpa_source_state_hash") != snapshot.StateHash ||
            CandidateParameter(visit, "route.snapshot_policy") != "one_connector_then_fresh_snapshot" ||
            CandidateParameter(visit, "social_route.position_source") != "npcs.social_interaction.current_loaded_instance" ||
            CandidateInt(visit, "social_route.remaining_connector_count") is not > 1 ||
            CandidateParameter(visit, "continuation.option_id") != visit.OptionId ||
            CandidateParameter(visit, "continuation.npc_name") != CandidateParameter(visit, "npc_name") ||
            CandidateParameter(visit, "continuation.target_location") != CandidateParameter(visit, "target_location") ||
            CandidateParameter(visit, "route.projected_end_map") != CandidateParameter(visit, "target_location") ||
            CandidateInt(visit, "route.projected_end_x") is not int x || x < 0 ||
            CandidateInt(visit, "route.projected_end_y") is not int y || y < 0 ||
            CandidateInt(visit, "expected_friendship_delta") is not > 0 ||
            visit.OptionId == "social.gift_npc" && (visit.SlotIndex is not >= 0 ||
                CandidateInt(visit, "continuation.slot_index") != visit.SlotIndex || visit.QualifiedItemId.Length == 0 ||
                CandidateParameter(visit, "continuation.qualified_item_id") != visit.QualifiedItemId) ||
            visit.Parameters.Where(p => p.Name == "social_route.earliest_arrival_minute").Take(2).ToArray() is not [var gate] ||
            !int.TryParse(gate.Value, out var floor) || direct.EstimatedMinutes is not > 0 ||
            CandidateInt(visit, ConnectorRouteExecutionBudgetPolicy.SocialFollowupMinutes) is not int suffix || suffix <= 0 ||
            ConnectorRouteExecutionBudgetPolicy.UnpaidMinutes(visit.Parameters) != suffix ||
            CloseReserve(direct) is not int reserve || reserve <= suffix)
            return null;

        var until = floor - (long)GameClockBudgetPolicy.ClockMinutesBetween(0, clock);
        if (until <= (long)direct.EstimatedMinutes.Value + suffix ||
            until + reserve - suffix > Math.Min(minutes, close.MinutesUntilSleepDebt) ||
            close.HomeMinutes(CandidateParameter(visit, "target_location"), (x, y)) is null ||
            !KnownSocialReturn(snapshot, visit, clock, floor) ||
            CompareLocalWork(rows, snapshot, close, ledger, read, minutes, energy, free) is not { } local)
            return null;

        foreach (var row in local.Order(OrderedCandidates(rows).ToArray()))
        {
            if (!local.Useful.Contains(row) || !local.Reasons.ContainsKey(row) || primary.Contains(row.CandidateId) ||
                rows.Count(r => r.CandidateId == row.CandidateId) != 1 ||
                visit.OptionId == "social.gift_npc" && CandidateInt(row, "tool_slot_index") == visit.SlotIndex)
                continue;
            // CompareLocalWork rejects known overflow. Here, unlike a normal
            // local fallback, require positive capacity evidence as well.
            var drops = MinimumDrops(row);
            if (drops.Count == 0 || drops.Keys.Any(p =>
                    new PickupStack(p.Quality).ExistingRoom(snapshot, p.Item) is null ||
                    visit.OptionId == "social.gift_npc" && p.Item == visit.QualifiedItemId)) continue;
            var pair = quote(row);
            if (pair.CandidateAudit.Where(a => a.Decision == "accepted").ToArray() is
                    [var work, var trip] && work.CandidateId == row.CandidateId && trip.CandidateId == visit.CandidateId &&
                pair.Steps is [_, .., { Kind: "traverse_connector" } next] && CloseReserve(next) == reserve &&
                next.Parameters.SingleOrDefault(p => p.Name == PlannedDayClose.DispatchParameter)?.Value is { } deadline &&
                int.TryParse(deadline, out var lastStart) &&
                work.CandidateMinutes > 0 && trip.CandidateMinutes > 0 &&
                (long)work.CandidateMinutes + trip.CandidateMinutes + suffix < until)
                return (row, Math.Min(lastStart, floor - suffix - trip.CandidateMinutes - 1));
        }
        return null;
    }

    // The job can be dispatched later than it was priced. Tighten the normal
    // per-step deadline; do not keep the quoted connector in the queue.
    private static bool BoundSocialGateWork(SmallModelPlanEnvelope single, int finishBy, int clock)
    {
        var start = finishBy - single.CandidateAudit.Single(a => a.Decision == "accepted").CandidateMinutes;
        if (start < GameClockBudgetPolicy.ClockMinutesBetween(0, clock)) return false;
        foreach (var step in single.Steps)
        {
            var limit = step.Parameters.Single(p => p.Name == PlannedDayClose.DispatchParameter);
            limit.Value = Math.Min(int.Parse(limit.Value), start).ToString();
            start += step.EstimatedMinutes ?? 0;
        }
        return true;
    }

    // Only the observed leave-and-return gap warrants this comparison.
    // A scheduled return does not prove that the person has arrived.
    private static bool KnownSocialReturn(SnapshotEnvelope snapshot, PolicyEventCandidatePrediction visit, int clock, int floor)
    {
        var name = CandidateParameter(visit, "npc_name");
        var map = CandidateParameter(visit, "target_location");
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(map) ||
            !NpcCurrentScheduleSnapshotAuditor.TryReadFieldValue(snapshot, "npcs", "schedules", out var schedules) ||
            schedules.ValueKind != JsonValueKind.Array ||
            schedules.EnumerateArray().Where(s => ReadString(s, "name") == name).Take(2).ToArray() is not [var person] ||
            string.IsNullOrWhiteSpace(ReadString(person, "schedule_key")) ||
            !NpcCurrentLoadedSchedulePresenceResolver.TryActiveEntries(person, out var entries)) return false;
        int previous = -1;
        bool away = false, returned = false;
        foreach (var entry in entries.EnumerateArray())
        {
            var target = ReadString(entry, "target_location_name");
            if (string.IsNullOrWhiteSpace(target) || ReadIntOptional(entry, "time") is not int time ||
                time <= previous || !NpcCurrentLoadedSchedulePresenceResolver.IsNativeScheduleTime(time)) return false;
            previous = time;
            if (time == 0 || GameClockBudgetPolicy.ClockMinutesBetween(0, time) > floor) continue;
            if (target != map) away = true;
            else if (away) { returned = time > clock; away = false; }
        }
        return returned && !away;
    }
}
