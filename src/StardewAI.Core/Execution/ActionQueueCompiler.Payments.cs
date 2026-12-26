using System.Collections.Generic;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Core.Infrastructure;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Execution;

public sealed partial class ActionQueueCompiler
{
    private static IEnumerable<string> ValidatePayment(
        SmallModelAction action, SnapshotEnvelope snapshot, PurchaseBudget payments)
    {
        if (action.OptionId == "executor.buy_shop_item")
            return ValidateBuyShopItemPlan(action, snapshot, payments);
        var paymentBlock = action.OptionId switch
        {
            "executor.purchase_animal" => payments.Check(NativeShopCurrencies.Money,
                AnimalPurchaseIntParameter(action, "expected_price"), true, AnimalPurchaseIntParameter(action, "expected_money_before")),
            "executor.construct_building" => payments.Check(NativeShopCurrencies.Money,
                ReadIntParameter(action, "construction_build_cost"), true, ReadIntParameter(action, "expected_money_before")),
            "executor.submit_tool_upgrade" => payments.Check(NativeShopCurrencies.Money,
                ReadIntParameter(action, "tool_upgrade_price_gold"), true, ReadIntParameter(action, "tool_upgrade_money_before")),
            "executor.purchase_farmhouse_upgrade" => payments.Check(NativeShopCurrencies.Money,
                ReadIntParameter(action, "price"), true, ReadIntParameter(action, "expected_money_before")),
            "executor.choose_animal_purchase_response" when AnimalPurchaseIntParameter(action, "expected_price") is int price =>
                payments.Check(NativeShopCurrencies.Money, price, quotedBalance: AnimalPurchaseIntParameter(action, "expected_money_before")),
            "executor.traverse_connector" or "executor.interact" => payments.Approach(action.Parameters),
            _ => null
        };
        return paymentBlock is null ? [] : [paymentBlock];
    }

    // One dispatch sees one fresh wallet. Earlier purchases are already reflected
    // there; only compilation accumulates projected debits across the queue.
    internal static string[] RecheckPayment(SmallModelAction action, SnapshotEnvelope snapshot,
        StrategyCommitmentLedger ledger)
    {
        var payments = new PurchaseBudget(snapshot, ledger);
        if (action.OptionId == "executor.traverse_connector" &&
            ReadParameter(action, ToolUpgradeSupply.RouteStage) == "route_to_blacksmith_tool_upgrade" &&
            ToolUpgradeSupply.BlockReason(snapshot, ledger) is string reason)
            return [reason];

        if (action.OptionId == "executor.submit_tool_upgrade")
            return ValidateToolUpgradePlan(action, snapshot, ledger, connectorTiles: null);

        if (!payments.HasClaims && ReadParameter(action, "continuation.seed_purchase_marker") is null)
            return [];

        // Never take a posted price as authority. The shop validator resolves
        // stock, and the farmhouse material check also verifies its live quote.
        if (action.OptionId == "executor.purchase_animal")
        {
            var reasons = ValidateAnimalPurchasePlan(action, snapshot);
            if (reasons.Length > 0) return reasons;
        }
        if (action.OptionId == "executor.choose_animal_purchase_response")
        {
            var conflict = payments.Animal(AnimalPurchaseParameter(action, "animal_type_id"),
                AnimalPurchaseParameter(action, "target_location_id"),
                AnimalPurchaseParameter(action, "candidate_identity_sha256"));
            if (conflict is not null) return [conflict];
        }
        if (action.OptionId == "executor.construct_building")
        {
            var row = ReadParameter(action, "construction_purpose") == "general_strategy"
                ? GeneralBuildingConstructionRow(snapshot, ReadParameter(action, "construction_building_type"),
                    ReadParameter(action, "placement_location_id"))
                : QuestBuildingRow(snapshot, ReadParameter(action, "quest_id"));
            if (row is not { } quote || NullableReadInt(quote, "build_cost") is not int cost ||
                cost != ReadIntParameter(action, "construction_build_cost") ||
                NullableReadInt(quote, "expected_money_before") != ReadIntParameter(action, "expected_money_before"))
                return ["payment_building_quote_unavailable"];
        }
        return [.. ValidatePayment(action, snapshot, payments)];
    }
}
