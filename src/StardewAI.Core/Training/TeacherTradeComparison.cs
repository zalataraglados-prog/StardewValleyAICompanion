using System;
using System.Collections.Generic;
using System.Linq;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;

namespace StardewAI.Core.Training;

internal static class TeacherTradeComparison
{
    // A shop click can fund work now. A first hop cannot. Give deferred
    // alternatives the benefit of their full quote, but never count both
    // shipping and selling the same stack as two independent proceeds.
    internal static decimal? DeferredTradeCeiling(PolicyEventCandidatePrediction[] bound)
    {
        if (bound.Length == 0) return null;
        var quotes = new Dictionary<int, long>();
        foreach (var row in bound)
        {
            if (row.SlotIndex is not int slot || slot < 0 || row.UnitPrice <= 0 || row.Quantity <= 0 ||
                row.OptionId is not ("economy.ship_items" or "economy.sell_items") ||
                row.Kind is not ("route_connector_tile" or "interact_endpoint" or "ship_inventory_item_to_bin") ||
                (row.OptionId == "economy.ship_items" && row.Quantity != 1) ||
                (row.Kind == "ship_inventory_item_to_bin" && row.OptionId != "economy.ship_items"))
                return null;
            quotes.TryGetValue(slot, out var prior);
            quotes[slot] = Math.Max(prior, (long)row.UnitPrice * row.Quantity);
        }
        return quotes.Values.Sum(value => (decimal)value);
    }

    // Compare opportunities, not realized income. Only reorder the ready
    // trade slots within one stage; never rank a first hop as a completed sale.
    internal static void Order(PolicyEventCandidatePrediction[] scheduled, IReadOnlyDictionary<string, long> costs)
    {
        var opportunities = scheduled.Where(c => c.TimelineStatus == "ready_now" && c.Available &&
            c.AllowedNow == true && c.BlockReasons.Length == 0 &&
            c.OptionId is "economy.sell_items" or "economy.ship_items" &&
            c.Kind is "route_connector_tile" or "interact_endpoint" or "sell_shop_item" or "ship_inventory_item_to_bin" &&
            c.UnitPrice > 0 && c.Quantity > 0 && (c.Kind == "sell_shop_item" || c.EstimatedTicks > 0) &&
            (c.OptionId != "economy.ship_items" || c.Quantity == 1))
            .Select(c =>
            {
                var cost = costs.TryGetValue(c.CandidateId, out var value) ? value : 0;
                var net = (long)c.UnitPrice * c.Quantity - cost;
                var minutes = GameClockBudgetPolicy.TicksToGameMinutes(c.EstimatedTicks);
                return new { Candidate = c, Net = net, Cost = cost, Rate = (decimal)net / minutes,
                    Overnight = c.OptionId == "economy.ship_items" };
            })
            .GroupBy(x => x.Candidate.Kind is "sell_shop_item" or "ship_inventory_item_to_bin"
                ? "terminal" : x.Candidate.Kind);

        foreach (var group in opportunities)
        {
            var ranks = group.Select(x => x.Candidate.Rank).ToArray();
            var ordered = group.OrderByDescending(x => x.Rate)
                .ThenByDescending(x => x.Net)
                .ThenBy(x => x.Overnight)
                .ThenBy(x => x.Cost)
                .ThenByDescending(x => x.Candidate.Score)
                .ThenBy(x => x.Candidate.QualifiedItemId, StringComparer.Ordinal)
                .ThenBy(x => x.Candidate.ShopId, StringComparer.Ordinal);
            var i = 0;
            foreach (var row in ordered)
            {
                var rank = ranks[i++];
                row.Candidate.Rank = rank;
                scheduled[rank - 1] = row.Candidate;
            }
        }
    }
}
