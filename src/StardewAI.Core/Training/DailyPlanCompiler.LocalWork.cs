using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Strategy;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Training;

public sealed partial class DailyPlanCompiler
{
    // A route or interaction can support a bound goal. Without a primary,
    // it cannot replace local work in either the preview or the live queue.
    public static bool HasWorkPurpose(string optionId, string kind, bool hasPrimary, bool isPrimary)
    {
        if (isPrimary) return true;
        if (optionId?.StartsWith("minigame.", StringComparison.Ordinal) == true) return false;
        return hasPrimary || kind is not ("route_connector_tile" or "move_to_tile" or "wait_ticks" or "interact_endpoint");
    }

    internal readonly record struct Product(string Item, int Quality);
    private sealed record LocalQuote(PolicyEventCandidatePrediction Row, (int X, int Y) Stand,
        int Minutes, int Work, int Home, int Reserve, Dictionary<Product, int> Drops, bool Needed, bool ReturnPickup);

    private const string LocalPair = "optional_local_pair_replan_after_first";
    private const string LocalGap = "optional_local_production_gap";
    private const string LocalPickup = "optional_local_return_pickup";
    private const string LocalDetour = "optional_local_short_detour";

    private sealed class LocalComparison
    {
        internal readonly HashSet<PolicyEventCandidatePrediction> Deferred = new();
        internal readonly HashSet<PolicyEventCandidatePrediction> NoSpace = new();
        internal readonly Dictionary<PolicyEventCandidatePrediction, string> Reasons = new();
        internal readonly Dictionary<PolicyEventCandidatePrediction, PolicyEventCandidatePrediction> Preferred = new();
        internal readonly HashSet<PolicyEventCandidatePrediction> Useful = new();
        internal readonly HashSet<PolicyEventCandidatePrediction> UsesLastSlot = new();
        internal readonly HashSet<PolicyEventCandidatePrediction> SuppliesStorage = new();

        private PolicyEventCandidatePrediction? storageFirst;
        internal readonly List<LocalQuote> StackableWork = new();

        // Prefer nearby work only when it replenishes the very stack we
        // would put away. The next snapshot must account for loose drops.
        internal PolicyEventCandidatePrediction? BeforeDeposit(PolicyEventCandidatePrediction deposit, int walk) =>
            StackableWork.Where(q => q.Minutes < walk && q.Drops.Keys.Any(k => k.Item == deposit.QualifiedItemId))
                .OrderBy(q => q.Minutes + q.Home).ThenBy(q => q.Row.Rank)
                .Select(q => q.Row).FirstOrDefault();

        // Keep the original quote. The preference explains ordering only, and
        // cannot by itself authorize a detour on the last leg home.
        internal string[]? AcceptedReasons(PolicyEventCandidatePrediction row) =>
            !Reasons.TryGetValue(row, out var quote) ? null :
            row == storageFirst ? new[] { "fits_aggregate_budget", quote, "optional_local_keep_storage_output_slot" } :
                new[] { "fits_aggregate_budget", quote };

        // First compare equivalent sources. Within the feasible discretionary
        // slots only, prefer a demonstrated use to an incidental detour.
        internal PolicyEventCandidatePrediction[] Order(PolicyEventCandidatePrediction[] rows)
        {
            var choices = rows.Where(Reasons.ContainsKey).Select(row => Preferred.GetValueOrDefault(row, row))
                .OrderByDescending(Useful.Contains).ToArray();
            // Only break a tie between two useful jobs. The other item stays
            // eligible if the preferred action fails a subsequent admission check.
            if (choices.Length > 1 && Useful.Contains(choices[0]) && UsesLastSlot.Contains(choices[0]) &&
                Array.FindIndex(choices, SuppliesStorage.Contains) is > 0 and var position)
            {
                var preferred = choices[position];
                Array.Copy(choices, 0, choices, 1, position);
                choices[0] = preferred;
                storageFirst = preferred;
            }
            var index = 0;
            return rows.Select(row => Reasons.ContainsKey(row) ? choices[index++] : row).ToArray();
        }
    }

    private static LocalComparison? CompareLocalWork(PolicyEventCandidatePrediction[] rows, SnapshotEnvelope snapshot,
        PlannedDayClose close, StrategyCommitmentLedger? ledger, StrategyCommitmentRead? read, int minutes, int energy, int? emptySlots)
    {
        var ordered = OrderedCandidates(rows).Where(Discretionary).ToArray();
        if (ordered.Length == 0) return null;
        var result = new LocalComparison();
        var map = ReadStateFieldString(snapshot, "player", "location_id");
        var gaps = TeacherProductionTradeBudget.AcquisitionGaps(snapshot, ledger, read);
        var quotes = new List<LocalQuote>();
        var capacity = new PickupCapacity();
        var yields = new MinimumYieldCapacity(snapshot, emptySlots);
        var direct = PlanTileProjection.RouteOrigin(snapshot, [], map) is { } start
            ? close.HomeMinutes(map, start, compareWork: true) : null;
        foreach (var row in ordered)
        {
            var steps = CandidateSteps(row, false).ToArray();
            if (steps.Length == 0) continue;
            var total = steps.Sum(s => s.EstimatedMinutes ?? 0);
            var reserve = close.Reserve(row, [], steps, false);
            // Leave the existing budget and return guards in charge of infeasible work.
            if (reserve is null || total + reserve > minutes || row.EnergyCost >= energy && row.EnergyCost > 0) continue;
            if (direct is null || row.LocationId != map || PlanTileProjection.RouteGrid(snapshot) is null ||
                CandidateInt(row, "stand_tile_x") is not int x || CandidateInt(row, "stand_tile_y") is not int y ||
                CandidateInt(row, "route_distance_tiles") is not int tiles || tiles < 0 ||
                tiles > ConnectorRouteExecutionBudgetPolicy.MaximumMovementTiles ||
                PlanTileProjection.EndTile(snapshot, steps, steps.Length) != (x, y) ||
                CandidateOptionAvailabilityEvaluator.CurrentRouteDistance(snapshot, x, y) != tiles ||
                close.HomeMinutes(map, (x, y), compareWork: true) is not int home)
            {
                result.Deferred.Add(row);
                continue;
            }
            var drops = MinimumDrops(row);
            if (!yields.Fits(drops))
            {
                result.NoSpace.Add(row);
                continue;
            }
            var work = Math.Max(1, total - ConnectorRouteExecutionBudgetPolicy.WalkMinutes(tiles));
            // A quick pickup may round to the same time as walking. Bound its
            // marginal trip by one clock step, not a price per item or XP point.
            // Leave another step free after the full trip and any dated reserve.
            const int clockStepMinutes = 10;
            var detour = total + home - direct.Value;
            var returnPickup = row.Kind == "collect_spawned_object" && row.EnergyCost == 0 && row.Quantity > 0 &&
                detour > 2 * work && detour <= clockStepMinutes &&
                minutes - total - reserve.Value >= clockStepMinutes &&
                Math.Min(minutes, close.MinutesUntilSleepDebt) - total - home >= clockStepMinutes &&
                emptySlots.HasValue && capacity.Project(snapshot, steps) is { } pickup && pickup.SlotsAfter <= emptySlots.Value;
            quotes.Add(new(row, (x, y), total, work, home, reserve.Value, drops,
                drops.Keys.Any(p => gaps.Needs(p.Item, p.Quality)), returnPickup));
        }
        if (direct is not int baseline) return result;

        // Keep the original work/travel test for other incidental work.
        // A pair is a lookahead, never two authorizations against one snapshot.
        var routes = new CandidateOptionAvailabilityEvaluator.ProjectedStandRoutes();
        foreach (var group in quotes.GroupBy(q => (q.Row.OptionId, q.Row.Kind, q.Row.ExpectedReward,
                     Products: q.Drops.Count == 0 ? q.Row.CandidateId : string.Join("|", q.Drops.Keys
                         .OrderBy(k => k.Item, StringComparer.Ordinal).ThenBy(k => k.Quality)))))
        {
            var options = new List<(LocalQuote First, int Cost, int Count)>();
            foreach (var first in group)
            {
                var cost = first.Minutes + first.Home - baseline;
                var count = first.Needed || first.ReturnPickup || cost - first.Work <= first.Work ? 1 : 0;
                foreach (var second in group)
                {
                    if (first == second || first.Row.TileX == second.Row.TileX && first.Row.TileY == second.Row.TileY ||
                        first.Row.EnergyCost + second.Row.EnergyCost >= energy || second.Row.EnergyCost > first.Row.EnergyCost ||
                        second.Row.Kind != "clear_obstacle_tile" || first.Drops.Count == 0 ||
                        !first.Drops.All(p => second.Drops.TryGetValue(p.Key, out var qty) && qty >= p.Value) ||
                        !yields.Fits(first.Drops, second.Drops) ||
                        routes.Find(snapshot, first.Stand, second.Stand.X, second.Stand.Y, second.Stand) is not { } path)
                        continue;
                    var leg = ConnectorRouteExecutionBudgetPolicy.WalkMinutes(path.Distance) + second.Work;
                    var marginal = leg + second.Home - first.Home;
                    var both = first.Minutes + leg + second.Home - baseline;
                    if (first.Minutes + leg + second.Reserve > minutes || marginal > 2 * second.Work ||
                        both > 2 * (first.Work + second.Work) || count > 0 && (long)both * count >= cost * 2L) continue;
                    cost = both;
                    count = 2;
                }
                if (count == 0) result.Deferred.Add(first.Row);
                else
                {
                    options.Add((first, cost, count));
                    if (first.Row.Kind == "clear_obstacle_tile" && yields.FitsExistingStacks(first.Drops))
                        result.StackableWork.Add(first);
                    if (first.Needed)
                    {
                        result.Useful.Add(first.Row);
                        if (gaps.StorageIngredient is { } need && yields.UsesLastSlot(first.Drops) is bool uses)
                        {
                            if (uses) result.UsesLastSlot.Add(first.Row);
                            else if (first.Drops.Any(p => p.Key.Item == need.Item && p.Value >= need.Missing))
                                result.SuppliesStorage.Add(first.Row);
                        }
                    }
                    result.Reasons[first.Row] = count == 2 ? LocalPair :
                        first.Needed ? LocalGap : first.ReturnPickup ? LocalPickup : LocalDetour;
                }
            }
            // Never price one product in units of another. Promote a cheaper
            // approach only if no guaranteed output or energy efficiency is lost.
            if (options.Count < 2) continue;
            var anchor = options[0].First;
            var best = options.Where(o => o.First.Row.EnergyCost <= anchor.Row.EnergyCost &&
                    anchor.Drops.All(p => o.First.Drops.TryGetValue(p.Key, out var qty) && qty >= p.Value))
                .OrderBy(o => (double)o.Cost / o.Count).ThenBy(o => o.First.Row.EnergyCost).First().First;
            result.Preferred[anchor.Row] = best.Row;
            result.Preferred[best.Row] = anchor.Row;
        }
        return result;
    }

    // Do not extract a convenient prefix from a mixed calendar. Only a single
    // locally priced action may interrupt the final leg, with its own escape.
    public static bool IsHomeboundWork(SnapshotEnvelope snapshot, SmallModelPlanEnvelope plan,
        PolicyEventCandidatePrediction row)
    {
        var map = ReadStateFieldString(snapshot, "player", "location_id");
        if (!CanQuoteHomeboundWork(row, map) || !SingleReservedJob(snapshot, plan, row, map)) return false;
        if (row.Kind == "transfer_inventory_item") return IsWorkDeposit(snapshot, plan, row);
        return plan.CandidateAudit.Single(a => a.Decision == "accepted").Reasons.Any(r =>
                r is LocalGap or LocalPair or LocalPickup or LocalDetour);
    }

    private static bool SingleReservedJob(SnapshotEnvelope snapshot, SmallModelPlanEnvelope plan,
        PolicyEventCandidatePrediction row, string map) =>
        !string.IsNullOrWhiteSpace(map) && row.LocationId == map && plan.StateHash == snapshot.StateHash && plan.Steps.Length > 0 &&
            plan.CandidateAudit.Where(a => a.Decision == "accepted").ToArray() is [var accepted] &&
            accepted.CandidateId == row.CandidateId &&
            plan.Steps.All(step => step.TargetLocation == map &&
                step.Parameters.Any(p => p.Name == PlannedDayClose.ReserveParameter && int.TryParse(p.Value, out var reserve) && reserve > 0) &&
                step.Parameters.Any(p => p.Name == PlannedDayClose.DispatchParameter && int.TryParse(p.Value, out _)));

    public static bool CanQuoteHomeboundWork(PolicyEventCandidatePrediction row, string map) =>
        row.LocationId == map && (Discretionary(row) || FullBagSlotRelease(row) || YieldSpaceRelease(row));

    public static bool CanPrecedeWithLocalDrop(PolicyEventCandidatePrediction row, EventCandidate? beforeDeposit = null)
    {
        // Only the reviewed homeward job may collect into its own sole stack.
        // Match already proved room. Dispatch just the pickup and reprice storage.
        if (beforeDeposit is { } drop)
        {
            bool Matches(string name, int value) =>
                drop.Parameters.Where(p => p.Name == name).Take(2).ToArray() is [var arg] &&
                int.TryParse(arg.Value, out var actual) && actual == value;
            return FullBagSlotRelease(row) && drop.Kind == "pickup_debris_item" &&
                drop.LocationId == row.LocationId && drop.QualifiedItemId == row.QualifiedItemId &&
                CandidateInt(row, "quality") is int quality && Matches("item_quality", quality) &&
                row.Quantity is int count && Matches("inventory_item_total_before", count);
        }
        if (row.OptionId != "social.talk_npc") return Discretionary(row);
        if (Untimed(row)) return true;

        // A remote greeting inherits the connector's hours. Only a resolved,
        // open route with a projected gate window can use the plan's slack.
        // ReviewLocalDropAsync checks the round trip against every stamped deadline.
        return row.Kind == "route_connector_tile" && ReadyWithoutWait(row) &&
            row.AllowedNow == true && row.AllowedToday == true &&
            CandidateParameter(row, "execution_option_id") == "executor.traverse_connector" &&
            CandidateParameter(row, "route.connector_resolved") == "true" &&
            CandidateInt(row, ConnectorRouteExecutionBudgetPolicy.EarliestGateFinish) is int opens &&
            CandidateInt(row, ConnectorRouteExecutionBudgetPolicy.LatestGateFinish) is int latest && opens <= latest &&
            DailyGreeting.Target(row.OptionId, row.Kind, row.CandidateId,
                row.Parameters.Select(p => (p.Name, p.Value))) is not null;
    }

    private static bool Discretionary(PolicyEventCandidatePrediction row) =>
        row.Kind is "clear_obstacle_tile" or "harvest_tree_product" or "harvest_fruit_tree" or
            "harvest_bush" or "harvest_ginger" or "collect_spawned_object" &&
        Untimed(row) && row.EnergyCost >= 0 &&
        !row.Parameters.Any(p => p.Name.StartsWith("continuation.", StringComparison.Ordinal) ||
            p.Name.StartsWith("teacher_route.", StringComparison.Ordinal) ||
            p.Name.StartsWith("grandpa_", StringComparison.Ordinal) || p.Name.StartsWith("reservation.", StringComparison.Ordinal));

    private static Dictionary<Product, int> MinimumDrops(PolicyEventCandidatePrediction row)
    {
        var drops = new Dictionary<Product, int>();
        var json = CandidateParameter(row, "tree_chop_guaranteed_minimum_outputs_json");
        if (json.Length == 0) json = CandidateParameter(row, "expected_output_items_json");
        if (json.Length == 0 && row.Kind == "clear_obstacle_tile" &&
            CandidateParameter(row, "clear_output_projection_status") == "exact")
            json = CandidateParameter(row, "clear_output_items_json");
        if (json.Length == 0)
        {
            if (row.Kind == "clear_obstacle_tile" || row.QualifiedItemId.Length == 0 || row.Quantity <= 0) return drops;
            var quality = row.Kind == "collect_spawned_object"
                ? int.TryParse(ParseValue(row.ExpectedEffect, "projected_harvest_quality="), out var q) ? q : 0
                : CandidateInt(row, "expected_output_quality") ?? 0;
            if (quality >= 0) drops[new(row.QualifiedItemId, quality)] = row.Quantity;
            return drops;
        }
        return ReadMinimumDrops(json);
    }

    internal static Dictionary<Product, int> ReadMinimumDrops(string json)
    {
        var drops = new Dictionary<Product, int>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return drops;
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) return new();
                var id = ReadString(item, "qualified_item_id");
                if (id.Length == 0) id = ReadString(item, "qualifiedItemId");
                if (id.Length == 0) id = ReadString(item, "QualifiedItemId");
                var amount = ReadIntOptional(item, "quantity_min") ?? ReadIntOptional(item, "quantityMin") ??
                    ReadIntOptional(item, "quantity") ?? ReadInt(item, "Quantity");
                var quality = ReadIntOptional(item, "quality") ?? ReadInt(item, "Quality");
                if (id.Length == 0 || amount <= 0 || quality < 0 || !drops.TryAdd(new(id, quality), amount)) return new();
            }
        }
        catch (JsonException) { return new(); }
        return drops;
    }
}
