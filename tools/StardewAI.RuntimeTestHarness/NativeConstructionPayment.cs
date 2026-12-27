using System.Text.Json;
using StardewAI.Contracts.Training;

namespace StardewAI.RuntimeTestHarness;

internal static class NativeConstructionPayment
{
    public static bool Matches(TrainingExecutionRequest request, int money, int price,
        IEnumerable<(string Id, int Amount)> ingredients,
        Func<string, IEnumerable<(int Slot, int Stack)>> inventory)
    {
        if (money != request.ExpectedMoneyBefore || price != request.Price || price < 0 || money < price)
            return false;

        var costs = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (id, amount) in ingredients)
            if (amount <= 0 || !costs.TryAdd(id, amount))
                return false;

        using var document = JsonDocument.Parse(request.ConstructionMaterialsJson);
        foreach (var row in document.RootElement.EnumerateArray())
        {
            var id = row.GetProperty("qualified_item_id").GetString();
            if (id is null || !costs.Remove(id, out var required) || required != row.GetProperty("required_count").GetInt32())
                return false;
            var stacks = inventory(id).ToArray();
            var total = stacks.Sum(stack => (long)stack.Stack);
            if (total != row.GetProperty("available_count").GetInt32() || total < required)
                return false;

            // Older quotes had counts only. A bound ReduceId prefix must still consume
            // precisely the slots and amounts checked against the reservation ledger.
            if (!row.TryGetProperty("reverse_slot_consumption_plan", out var plan))
            {
                if (row.TryGetProperty("consumption_plan_status", out _))
                    return false;
                continue;
            }
            if (plan.ValueKind != JsonValueKind.Array)
                return false;
            var index = 0;
            foreach (var debit in plan.EnumerateArray())
            {
                if (index >= stacks.Length || required <= 0)
                    return false;
                var (slot, stack) = stacks[index++];
                var amount = Math.Min(required, stack);
                if (slot < 0 || amount <= 0 || debit.GetProperty("slot_index").GetInt32() != slot ||
                    debit.GetProperty("qualified_item_id").GetString() != id || debit.GetProperty("amount").GetInt32() != amount)
                    return false;
                required -= amount;
            }
            if (required != 0)
                return false;
        }
        return costs.Count == 0;
    }
}
