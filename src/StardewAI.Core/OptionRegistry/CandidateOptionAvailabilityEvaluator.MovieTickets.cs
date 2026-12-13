using System;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Core.Infrastructure;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.OptionRegistry;

public sealed partial class CandidateOptionAvailabilityEvaluator
{
    private static bool MovieCashCovers(SnapshotEnvelope snapshot, long cost) =>
        ReadStateFieldValue(snapshot, "player", "money") is { ValueKind: JsonValueKind.Number } cash &&
        cash.TryGetInt32(out var balance) && balance >= cost;

    private static bool CanFundMovieVisit(SnapshotEnvelope snapshot, EconomicCandidate quote, int missing, int reserve) =>
        missing is 1 or 2 && quote.UnitPrice is > 0 and <= 1000 && quote.OutputStack == 1 && quote.OutputQuality == 0 &&
        (quote.InfiniteStock || quote.Stock >= missing) &&
        MovieCashCovers(snapshot, (long)quote.UnitPrice * missing + reserve);

    private static EventCandidate[] MovieBoxOfficeCandidates(
        SnapshotEnvelope snapshot, MovieObjective objective, int needed, int held, int reserve)
    {
        if (ReadStateFieldValue(snapshot, "menus", "menu_specific_state") is not { ValueKind: JsonValueKind.Object } menu ||
            ReadString(menu, "kind") != "shop" || ReadString(menu, "shop_id") != "BoxOffice" ||
            ReadBool(menu, "read_only") != false || ReadBool(menu, "held_item_present") != false)
            return Array.Empty<EventCandidate>();

        var continuation = MovieContinuationParameters(objective);
        var prefix = "movie:" + objective.ObjectiveKey + ":ticket:";
        var location = ReadStateFieldString(snapshot, "player", "location_id");
        if (held >= needed)
            return new[] { new EventCandidate
            {
                CandidateId = prefix + "close", Kind = "recovery_close_menu", LocationId = location,
                Available = true, AllowedNow = true, AllowedToday = true, EstimatedTicks = 1,
                ExpectedEffect = "menus.active_menu.is_open=false;fresh_snapshot_replan_required=true",
                Parameters = continuation
            } };

        if (ReadStateFieldValue(snapshot, "menus", "shop_stock") is not { ValueKind: JsonValueKind.Object } stock ||
            ReadString(stock, "shop_id") != "BoxOffice" || NullableReadInt(stock, "currency") != 0 ||
            ReadBool(stock, "shop_on_purchase_present") != false || ReadBool(stock, "held_item_present") != false ||
            ReadBool(stock, "read_only") != false || !stock.TryGetProperty("entries", out var entries) ||
            entries.ValueKind != JsonValueKind.Array)
            return Array.Empty<EventCandidate>();

        // Retain the movie lease, but bind each individual purchase to the live quote.
        var missing = needed - held;
        var offers = BuyCandidates(snapshot, new[]
        {
            Parameter("continuation.option_id", "social.watch_movie"),
            Parameter("continuation.shop_id", "BoxOffice"),
            Parameter("continuation.qualified_item_id", "(O)809"),
            Parameter("continuation.max_unit_price", "1000")
        }).Where(row => row.Available && row.QualifiedItemId == "(O)809").Take(2).ToArray();
        if (offers.Length != 1 || string.IsNullOrWhiteSpace(offers[0].StockId))
            return Array.Empty<EventCandidate>();
        var quote = offers[0];
        var matches = entries.EnumerateArray().Where(e => ReadString(e, "synced_key") == quote.StockId).Take(2).ToArray();
        var waiting = ShopMenuSafetyWaitTicks(stock) > 0;
        if (matches.Length != 1 || !CanFundMovieVisit(snapshot, quote, missing, reserve) ||
            !waiting && ReadBool(stock, "executor_purchase_enabled") != true ||
            ShopVisitQuote.Balance(matches[0], "(O)809", quote.UnitPrice, waiting) is not int balance ||
            balance < (long)quote.UnitPrice * missing + reserve)
            return Array.Empty<EventCandidate>();

        return new[] { new EventCandidate
        {
            CandidateId = prefix + quote.CandidateId + ":missing=" + missing,
            Kind = "buy_shop_item", LocationId = location, ShopId = quote.ShopId,
            Available = true, AllowedNow = true, AllowedToday = true,
            ItemId = quote.ItemId, QualifiedItemId = quote.QualifiedItemId, DisplayName = quote.DisplayName,
            UnitPrice = quote.UnitPrice, TotalValue = quote.UnitPrice, Quantity = 1, EstimatedTicks = 1,
            ExpectedEffect = "movie_ticket_acquired_for_bound_movie_objective=true;fresh_snapshot_replan_required=true",
            Parameters = quote.Parameters.Concat(continuation.Where(p => p.Name != "continuation.option_id"))
                .Append(Parameter("continuation.movie_tickets_before", held.ToString(CultureInfo.InvariantCulture)))
                .Append(Parameter("continuation.movie_tickets_missing", missing.ToString(CultureInfo.InvariantCulture)))
                .ToArray()
        } };
    }
}
