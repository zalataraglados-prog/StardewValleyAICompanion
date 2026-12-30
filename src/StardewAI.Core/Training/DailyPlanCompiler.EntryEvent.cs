using System;
using System.Linq;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;

namespace StardewAI.Core.Training;

public sealed partial class DailyPlanCompiler
{
    // Price only a real event candidate. Never shorten the rejected social route,
    // issue its continuation or pre-credit either the introduction or a daily talk.
    internal static PolicyEventCandidatePrediction? EntryBeforeVisit(PolicyEventCandidatePrediction[] rows,
        string missedId, PolicyEventCandidatePrediction fallback, VanillaBasicQuestEventRoute route)
    {
        static string? Greeting(PolicyEventCandidatePrediction r) =>
            DailyGreeting.Target(r.OptionId, r.Kind, r.CandidateId, r.Parameters.Select(p => (p.Name, p.Value)));

        static bool OptionalVisit(PolicyEventCandidatePrediction r, string known) =>
            r.OptionId == "social.talk_npc" && Untimed(r) &&
            CandidateParameter(r, "grandpa_binding_rule_id") == "grandpa.direct.raise_friendships" &&
            CandidateParameter(r, "friendship_row_exists_before") == known;

        if (!OptionalVisit(fallback, "true") || Greeting(fallback) is null ||
            rows.Where(r => r.CandidateId == missedId).Take(2).ToArray() is not [var visit] ||
            visit.Rank >= fallback.Rank || !OptionalVisit(visit, "false") || Greeting(visit) != route.IntroducesNpc ||
            ResolvedDeparture(visit) is not { Kind: "warp" } hop || hop.Destination != route.TargetLocation ||
            CandidateParameter(visit, "target_location") == hop.Destination) return null;

        // The introduction has to be due, independently of the ordinary visit.
        var matches = rows.Where(r => r.OptionId == "quest.advance" && ReadyNow(r) &&
            r.Rank > 0 && r.Rank < visit.Rank && ResolvedDeparture(r) == hop).ToArray();
        if (matches.Count(r => Greeting(r) == route.IntroducesNpc &&
                CandidateParameter(r, "target_location") == CandidateParameter(visit, "target_location")) != 1 ||
            matches.Where(r => CandidateParameter(r, "quest_event_id") == route.EventId).Take(2).ToArray() is not [var entry] ||
            rows.Count(r => r.CandidateId == entry.CandidateId) != 1 ||
            entry.Parameters.GroupBy(p => p.Name).Any(g => g.Count() != 1)) return null;

        var id = $"quest:{route.QuestId}:{route.RuntimeType}";
        return entry.CandidateId.StartsWith(id + ":bound:route:", StringComparison.Ordinal) &&
            CandidateParameter(entry, "quest_candidate_id") == id &&
            CandidateParameter(entry, "quest_family") == "ordinary_quest" &&
            CandidateParameter(entry, "quest_id") == route.QuestId &&
            CandidateParameter(entry, "quest_runtime_type") == route.RuntimeType &&
            CandidateParameter(entry, "quest_next_action") == "trigger_location_event" &&
            CandidateParameter(entry, "quest_target_location") == hop.Destination &&
            CandidateInt(entry, "quest_route_remaining_connector_count") == 1 &&
            CandidateParameter(entry, "quest_event_script_sha256") == route.ScriptSha256 &&
            CandidateParameter(entry, "quest_event_required_mail_id") == route.RequiredMailId &&
            CandidateInt(entry, "quest_event_start_time_inclusive") == route.StartTimeInclusive &&
            CandidateInt(entry, "quest_event_end_time_inclusive") == route.EndTimeInclusive ? entry : null;
    }

    private static int? CloseReserve(SmallModelPlanStep step) =>
        step.Parameters.Where(p => p.Name == PlannedDayClose.ReserveParameter).ToArray() is [var p] &&
        int.TryParse(p.Value, out var minutes) && minutes > 0 ? minutes : null;

    internal static bool FitsEntryWindow(SmallModelPlanEnvelope original, SmallModelPlanEnvelope trip,
        VanillaBasicQuestEventRoute route, int now) =>
        original.Steps is [{ Kind: "traverse_connector", EstimatedMinutes: > 0 } before] &&
        trip.Steps is [{ Kind: "traverse_connector", EstimatedMinutes: > 0 } next] &&
        CloseReserve(before) is int oldReserve && CloseReserve(next) is int reserve &&
        (long)next.EstimatedMinutes.Value + reserve <= (long)before.EstimatedMinutes.Value + oldReserve &&
        route.InWindow(now) && route.InWindow(GameClockBudgetPolicy.AddClockMinutes(now, next.EstimatedMinutes.Value));
}
