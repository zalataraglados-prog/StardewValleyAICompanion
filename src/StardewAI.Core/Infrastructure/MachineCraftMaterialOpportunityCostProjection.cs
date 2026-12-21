using System;
using System.Text.Json;

namespace StardewAI.Core.Infrastructure;

internal sealed record MachineCraftMaterialOpportunityCost(
    string Status,
    int TotalSaleValue);

internal static class MachineCraftMaterialOpportunityCostProjection
{
    public static string StoreEvidence(MachineDemandProjection demand, JsonElement ingredientRows, bool usesWorkbench)
    {
        var cost = Evaluate(ingredientRows, usesWorkbench, useStorePrices: true);
        return ";machine_store_value_status=" + demand.StoreValue.Status +
            ";machine_store_backlog_net_value=" + demand.StoreValue.BacklogNetValue +
            ";machine_store_increment=" + demand.StoreValue.CapacityDeficitNetValue +
            ";machine_store_material_cost_status=" + cost.Status +
            ";machine_store_material_cost=" + cost.TotalSaleValue;
    }

    public static MachineCraftMaterialOpportunityCost Evaluate(
        JsonElement ingredientRows,
        bool usesWorkbench,
        bool useStorePrices = false)
    {
        if (ingredientRows.ValueKind != JsonValueKind.Array)
        {
            return new(
                "incomplete_ingredient_rows_unavailable",
                0);
        }

        var planProperty = usesWorkbench
            ? "native_consumption_plan"
            : "reverse_slot_consumption_plan";
        long total = 0;
        var consumedCount = 0;
        foreach (var ingredient in ingredientRows.EnumerateArray())
        {
            if (ingredient.ValueKind != JsonValueKind.Object ||
                !ingredient.TryGetProperty(
                    planProperty,
                    out var plan) ||
                plan.ValueKind != JsonValueKind.Array)
            {
                return new(
                    "incomplete_consumption_plan_unavailable",
                    0);
            }

            long consumedUnits = 0;
            foreach (var consumed in plan.EnumerateArray())
            {
                long saleValue;
                if (useStorePrices)
                {
                    if (!ReadCount(consumed, "sell_to_store_price", out var price) ||
                        !ReadCount(consumed, "amount", out var amount) || amount <= 0)
                        return new("incomplete_consumed_item_sale_value", 0);
                    consumedUnits += amount;
                    saleValue = (long)price * amount;
                }
                else if (consumed.ValueKind != JsonValueKind.Object ||
                    !consumed.TryGetProperty(
                        "total_sale_value",
                        out var value) ||
                    value.ValueKind != JsonValueKind.Number ||
                    !value.TryGetInt64(out saleValue) ||
                    saleValue < 0)
                {
                    return new(
                        "incomplete_consumed_item_sale_value",
                        0);
                }

                if (saleValue > int.MaxValue - total)
                {
                    return new(
                        "blocked_material_sale_value_overflow",
                        0);
                }
                total += saleValue;
                consumedCount++;
            }
            if (useStorePrices && (!ReadCount(ingredient, "required_count", out var required) ||
                required <= 0 || consumedUnits != required))
                return new("incomplete_consumption_plan_quantity", 0);
        }

        return consumedCount == 0
            ? new(
                "incomplete_no_consumed_material_rows",
                0)
            : new(
                "complete_exact_native_consumption_sale_value",
                (int)total);
    }

    private static bool ReadCount(JsonElement row, string key, out int count)
    {
        count = 0;
        return row.ValueKind == JsonValueKind.Object && row.TryGetProperty(key, out var value) &&
            value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out count) && count >= 0;
    }
}
