using System;
using System.Collections.Generic;
using System.Linq;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.OptionRegistry;

namespace StardewAI.Core.Training;

public sealed partial class DailyPlanCompiler
{
    public SmallModelPlanEnvelope CompileWithPrimaryGoal(
        IEnumerable<PolicyEventCandidatePrediction> candidates,
        string stateHash,
        int currentTime,
        IReadOnlyCollection<string> requiredCandidateIds,
        IReadOnlyCollection<string> primaryCandidateIds,
        string goalId = "daily.closed_loop",
        string executionMode = "training_singleplayer",
        int maxCandidates = 4,
        int? availableMinutes = null,
        int? energyBudget = null)
    {
        var rows = candidates.ToArray();
        var required = RequiredCandidateSet(rows, requiredCandidateIds);
        return CompileCore(rows, stateHash, goalId, executionMode, maxCandidates, availableMinutes, energyBudget,
            new JointCalendarBudget(currentTime), required, PrimaryCandidateSet(rows, primaryCandidateIds));
    }

    private static HashSet<string> PrimaryCandidateSet(
        PolicyEventCandidatePrediction[] rows, IReadOnlyCollection<string> primaryCandidateIds)
    {
        var primary = new HashSet<string>(primaryCandidateIds, StringComparer.Ordinal);
        // A primary group contains alternatives. Blocked alternatives remain ordinary
        // audited candidates; unlike required work, not every one must be executable.
        if (primary.Count != primaryCandidateIds.Count || primary.Any(string.IsNullOrWhiteSpace) ||
            primary.Any(id => rows.Count(row => row.CandidateId == id) != 1))
            throw new ArgumentException("Primary candidate IDs must name distinct, uniquely materialized candidates.");
        return primary;
    }

    // Several independent goals may be projected onto the same physical exit.
    // Reserve it only after admission. The arrival is not proof of any other goal.
    private static (string Source, int X, int Y, string Destination, int ToX, int ToY, string Kind)? ResolvedDeparture(
        PolicyEventCandidatePrediction row)
    {
        if (row.Kind != "route_connector_tile" || string.IsNullOrWhiteSpace(row.LocationId) ||
            row.TileX is not int x || row.TileY is not int y ||
            CandidateParameter(row, "route.connector_resolved") != "true" ||
            CandidateInt(row, "expected_arrival_tile_x") is not int toX ||
            CandidateInt(row, "expected_arrival_tile_y") is not int toY)
            return null;
        var to = CandidateParameter(row, "expected_target_location");
        var kind = CandidateParameter(row, "connector_kind");
        return !string.IsNullOrWhiteSpace(to) && !string.IsNullOrWhiteSpace(kind)
            ? (row.LocationId, x, y, to, toX, toY, kind) : null;
    }

    private static string? InventoryDepartureRecheck(IReadOnlyList<SmallModelPlanStep> steps)
    {
        // A confirmed item reward can change the next destination, but isn't a
        // speculative pickup for the separate post-catch capacity check.
        if (steps.Any(step => IsInventoryCollection(step) || IsInventoryReward(step)))
            return "departure_recheck_after_collection";

        // A pot consumes one bait. Donations instead expose the exact remaining stack.
        return steps.Any(step => step.Kind switch
        {
            "load_crab_pot_bait" =>
                step.Parameters.Any(p => p.Name == "expected_stack_before" && p.Value == "1"),
            "donate_community_center_item" or "donate_museum_item" or "donate_field_office_piece" =>
                step.Parameters.Any(p => p.Name == "expected_stack_after" && p.Value == "0"),
            _ => false
        }) ? "departure_recheck_after_slot_release" : null;
    }

    private static bool IsInventoryReward(SmallModelPlanStep step) => step.Kind switch
    {
        "claim_starter_gift" or "claim_community_center_bundle_reward" or "claim_adventure_guild_reward" => true,
        "claim_prize_ticket" => step.Parameters.Any(p => p.Name == "prize_ticket_stage" && p.Value == "collect_pending_ticket"),
        _ => false
    };

    private static bool IsInventoryCollection(SmallModelPlanStep step) => step.Kind is
        "catch_fish" or "collect_spawned_object" or "collect_crab_pot" or "pickup_debris" or
        "harvest_crop" or "harvest_giant_crop" or "harvest_ginger" or "harvest_bush" or
        "harvest_tree_product" or "harvest_fruit_tree" or "collect_machine_output" or
        "collect_animal_product" or "collect_auto_grabber_contents" or "collect_slime_ball";

    private static int? ShopDepartureTime(PolicyEventCandidatePrediction row)
    {
        if (row is not { TimelineStatus: "deferred", AllowedToday: true, AllowedNow: false,
                Available: true, BlockReasons.Length: 0,
                NextOpenTime: int opens, ClosesAt: int closes } ||
            !CandidateOptionAvailabilityEvaluator.IsShopOpeningWait(row.GateReasons) ||
            row.ScheduledStartTime != opens || opens < 600 || opens % 100 >= 60 || closes <= opens ||
            row.OptionId is not ("economy.sell_items" or "economy.buy_supplies") && !CrabPotSupplyIdentity.Matches(row) ||
            CandidateParameter(row, "shop_route.intermediate_warp_open") != "true" ||
            CandidateParameter(row, "continuation.option_id") != row.OptionId ||
            CandidateParameter(row, "continuation.shop_id") != row.ShopId || string.IsNullOrEmpty(row.ShopId) ||
            ResolvedDeparture(row) is not (_, _, _, var next, _, _, "warp") ||
            string.IsNullOrWhiteSpace(CandidateParameter(row, "continuation.target_location")) ||
            string.Equals(next, CandidateParameter(row, "continuation.target_location"), StringComparison.OrdinalIgnoreCase) ||
            CandidateInt(row, "estimated_minutes") is not int travel || travel <= 0 ||
            travel > GameClockBudgetPolicy.ClockMinutesBetween(opens, closes))
            return null;
        // Only count the measured first leg. Rebind on arrival; never assume
        // the next map, the actual door or the counter can already be used.
        var lead = GameClockBudgetPolicy.ClockMinutesBetween(600, opens) - travel;
        return GameClockBudgetPolicy.AddClockMinutes(600, Math.Max(0, lead / 10 * 10));
    }

    // Only the ready mailbox trip owns this action. Its first hop must already
    // be on the primary route; a closed shop is never promoted to ready.
    private static PolicyEventCandidatePrediction? SharedDepartureBeforeOpening(
        PolicyEventCandidatePrediction[] rows, string primaryId, JointCalendarBudget calendar, int? availableMinutes)
    {
        var shop = rows.FirstOrDefault(row => row.CandidateId == primaryId);
        if (shop is not { Kind: "route_connector_tile", TimelineStatus: "deferred", Available: true,
                AllowedToday: true, AllowedNow: false, EnergyCost: 0, BlockReasons.Length: 0,
                NextOpenTime: int opens, ClosesAt: int closes } ||
            !availableMinutes.HasValue || (shop.ScheduledStartTime ?? opens) != opens || closes <= opens ||
            ResolvedDeparture(shop) is not (_, _, _, var nextMap, var x, var y, "warp") ||
            calendar.BlockReason(shop, 0, rollingWait: true) is not null)
            return null;

        // Older pot-supply rows prove their shared exit with a ready mail
        // route and a typed multi-hop destination, not a shop approach flag.
        var legacySupply = CrabPotSupplyIdentity.Matches(shop) &&
            shop.GateReasons is ["shop_entrance_not_open_yet"] &&
            CandidateParameter(shop, "continuation.option_id") == shop.OptionId &&
            CandidateInt(shop, "crab_pot_supply_route.remaining_connector_count") > 1 &&
            CandidateParameter(shop, "continuation.target_location") == shop.ShopId && nextMap != shop.ShopId;
        if (!legacySupply && ShopDepartureTime(shop) is null)
            return null;

        var gap = TicksToMinutes(calendar.RemainingWaitTicks(shop));
        // Keep the original admission budget even if the early hop has to be
        // repeated after an interrupt. Charge only the actual accepted step.
        if (CandidateInt(shop, "estimated_minutes") is not int minutes || minutes <= 0 || minutes >= gap)
            return null;
        var trip = AdmissionRouteMinutes(shop, minutes);
        if (trip > availableMinutes.Value - gap || trip > GameClockBudgetPolicy.ClockMinutesBetween(opens, closes))
            return null;
        return rows.FirstOrDefault(row => IsReadyMailOnHop(row, shop, nextMap, x, y, minutes));
    }

    private static bool IsReadyMailOnHop(PolicyEventCandidatePrediction row, PolicyEventCandidatePrediction shop,
        string nextMap, int x, int y, int minutes) =>
            row is { OptionId: "mail.process_letter", Kind: "route_connector_tile", TimelineStatus: "ready_now",
                Available: true, AllowedToday: true, AllowedNow: true, EnergyCost: 0,
                BlockReasons.Length: 0, GateReasons.Length: 0, ScheduledWaitCost: null or 0 } &&
            row.LocationId == shop.LocationId && row.TileX == shop.TileX && row.TileY == shop.TileY &&
            CandidateParameter(row, "continuation.option_id") == row.OptionId &&
            !string.IsNullOrWhiteSpace(CandidateParameter(row, "continuation.mail_id")) &&
            CandidateParameter(row, "route.connector_resolved") == "true" &&
            CandidateParameter(row, "connector_kind") == "warp" &&
            CandidateParameter(row, "expected_target_location") == nextMap &&
            CandidateParameter(row, "continuation.target_location") == nextMap &&
            CandidateInt(row, "expected_arrival_tile_x") == x && CandidateInt(row, "expected_arrival_tile_y") == y &&
            CandidateInt(row, "estimated_minutes") == minutes;
}
