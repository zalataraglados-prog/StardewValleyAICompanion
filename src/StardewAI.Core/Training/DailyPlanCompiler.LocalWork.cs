using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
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
    private sealed record LocalQuote(PolicyEventCandidatePrediction Row, (int X, int Y) Stand,
        int Minutes, int Work, int Home, int Reserve, Dictionary<string, int> Drops, bool Needed);

    private sealed class LocalComparison
    {
        internal readonly HashSet<PolicyEventCandidatePrediction> Deferred = new();
        internal readonly Dictionary<PolicyEventCandidatePrediction, string> Reasons = new();
        internal readonly Dictionary<PolicyEventCandidatePrediction, PolicyEventCandidatePrediction> Preferred = new();

        // Substitute only within the original slots of comparable optional jobs.
        internal PolicyEventCandidatePrediction[] Order(PolicyEventCandidatePrediction[] rows) =>
            rows.Select(row => Preferred.GetValueOrDefault(row, row)).ToArray();
    }

    private static LocalComparison? CompareLocalWork(PolicyEventCandidatePrediction[] rows, SnapshotEnvelope snapshot,
        PlannedDayClose close, StrategyCommitmentLedger? ledger, StrategyCommitmentRead? read, int minutes, int energy)
    {
        var ordered = OrderedCandidates(rows).Where(Discretionary).ToArray();
        if (ordered.Length == 0) return null;
        var result = new LocalComparison();
        var map = ReadStateFieldString(snapshot, "player", "location_id");
        var gaps = new Dictionary<string, long>(StringComparer.Ordinal);
        TeacherProductionTradeBudget.Create(snapshot, ledger, StorageExpansionDemandProjection.Evaluate(snapshot), read, gaps);
        var quotes = new List<LocalQuote>();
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
            var work = Math.Max(1, total - ConnectorRouteExecutionBudgetPolicy.WalkMinutes(tiles));
            quotes.Add(new(row, (x, y), total, work, home, reserve.Value, drops, drops.Keys.Any(gaps.ContainsKey)));
        }
        if (direct is not int baseline) return result;

        // A side trip without a demonstrated use must not spend more time on
        // its extra travel than on the work. Compare against returning now.
        // A pair is a lookahead, never two authorizations against one snapshot.
        var routes = new CandidateOptionAvailabilityEvaluator.ProjectedStandRoutes();
        foreach (var group in quotes.GroupBy(q => (q.Row.OptionId, q.Row.Kind, q.Row.ExpectedReward,
                     Products: q.Drops.Count == 0 ? q.Row.CandidateId : string.Join("|", q.Drops.Keys.OrderBy(k => k, StringComparer.Ordinal)),
                     Quality: ParseValue(q.Row.ExpectedEffect, "projected_harvest_quality="))))
        {
            var options = new List<(LocalQuote First, int Cost, int Count)>();
            foreach (var first in group)
            {
                var cost = first.Minutes + first.Home - baseline;
                var count = first.Needed || cost - first.Work <= first.Work ? 1 : 0;
                foreach (var second in group)
                {
                    if (first == second || first.Row.TileX == second.Row.TileX && first.Row.TileY == second.Row.TileY ||
                        first.Row.EnergyCost + second.Row.EnergyCost >= energy || second.Row.EnergyCost > first.Row.EnergyCost ||
                        second.Row.Kind != "clear_obstacle_tile" || first.Drops.Count == 0 ||
                        !first.Drops.All(p => second.Drops.TryGetValue(p.Key, out var qty) && qty >= p.Value) ||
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
                    result.Reasons[first.Row] = count == 2 ? "optional_local_pair_replan_after_first" :
                        first.Needed ? "optional_local_production_gap" : "optional_local_short_detour";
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

    private static bool Discretionary(PolicyEventCandidatePrediction row) =>
        row.Kind is "clear_obstacle_tile" or "harvest_tree_product" or "harvest_fruit_tree" or
            "harvest_bush" or "harvest_ginger" or "collect_spawned_object" &&
        Untimed(row) && row.EnergyCost >= 0 &&
        !row.Parameters.Any(p => p.Name.StartsWith("continuation.", StringComparison.Ordinal) ||
            p.Name.StartsWith("teacher_route.", StringComparison.Ordinal) ||
            p.Name.StartsWith("grandpa_", StringComparison.Ordinal) || p.Name.StartsWith("reservation.", StringComparison.Ordinal));

    private static Dictionary<string, int> MinimumDrops(PolicyEventCandidatePrediction row)
    {
        var drops = new Dictionary<string, int>(StringComparer.Ordinal);
        var json = CandidateParameter(row, "tree_chop_guaranteed_minimum_outputs_json");
        if (json.Length == 0) json = CandidateParameter(row, "expected_output_items_json");
        if (json.Length == 0)
        {
            if (row.QualifiedItemId.Length > 0 && row.Quantity > 0) drops[row.QualifiedItemId] = row.Quantity;
            return drops;
        }
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return drops;
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) return new();
                var id = ReadString(item, "qualified_item_id");
                if (id.Length == 0) id = ReadString(item, "qualifiedItemId");
                var amount = ReadIntOptional(item, "quantity_min") ?? ReadIntOptional(item, "quantityMin") ?? ReadInt(item, "quantity");
                if (id.Length == 0 || amount <= 0 || ReadInt(item, "quality") != 0 || !drops.TryAdd(id, amount)) return new();
            }
        }
        catch (JsonException) { return new(); }
        return drops;
    }
}
