using System;
using System.Collections.Generic;
using System.Text.Json;

namespace StardewAI.Contracts.Execution;

// The bridge reports every matching physical stack. A plan may spend only a
// prefix of each stack, including zero. Never substitute a different slot live.
public sealed class FishPondRequestAllocation
{
    public const string CountsParameter = "request_item_take_counts_json";
    public int Slot { get; }
    public int Stack { get; }
    public int Take { get; }
    public string RuntimeType { get; }

    private FishPondRequestAllocation(int slot, int stack, int take, string runtimeType)
    {
        Slot = slot;
        Stack = stack;
        Take = take;
        RuntimeType = runtimeType;
    }

    // Only selection supplies an availability function. Rechecks and execution
    // replay the original counts, or the physical first-stack order of old queues.
    public static bool TryBind(string? slotsJson, string? item, int? quantity, string? countsJson,
        out FishPondRequestAllocation[] plan, Func<int, int, int>? available = null)
    {
        plan = Array.Empty<FishPondRequestAllocation>();
        if (string.IsNullOrWhiteSpace(slotsJson) || string.IsNullOrWhiteSpace(item) ||
            quantity is not > 0) return false;
        try
        {
            using var slots = JsonDocument.Parse(slotsJson!);
            var rows = slots.RootElement;
            if (rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() is < 1 or > 12) return false;
            var counts = countsJson is null ? null : JsonSerializer.Deserialize<int[]>(countsJson);
            if (countsJson is not null && counts?.Length != rows.GetArrayLength()) return false;
            var remaining = quantity.Value;
            var result = new FishPondRequestAllocation[rows.GetArrayLength()];
            var seen = new HashSet<int>();
            var i = 0;
            foreach (var row in rows.EnumerateArray())
            {
                if (row.ValueKind != JsonValueKind.Object ||
                    !row.TryGetProperty("slot_index", out var index) || index.ValueKind != JsonValueKind.Number ||
                    !index.TryGetInt32(out var slot) || slot is < 0 or >= 12 || !seen.Add(slot) ||
                    !row.TryGetProperty("stack", out var size) || size.ValueKind != JsonValueKind.Number ||
                    !size.TryGetInt32(out var stack) || stack <= 0 ||
                    !row.TryGetProperty("qualified_item_id", out var id) || id.ValueKind != JsonValueKind.String ||
                    id.GetString() != item || !row.TryGetProperty("runtime_type", out var type) ||
                    type.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(type.GetString())) return false;
                var take = counts?[i] ?? Math.Min(remaining, available?.Invoke(slot, stack) ?? stack);
                if (take < 0 || take > stack || take > remaining) return false;
                result[i++] = new FishPondRequestAllocation(slot, stack, take, type.GetString()!);
                remaining -= take;
            }
            if (remaining != 0) return false;
            plan = result;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    public static bool TryNext(FishPondRequestAllocation[] plan, int delivered, out int slot, out int stackBefore)
    {
        slot = -1;
        stackBefore = 0;
        if (delivered < 0) return false;
        foreach (var row in plan)
        {
            if (delivered < row.Take)
            {
                slot = row.Slot;
                stackBefore = row.Stack - delivered;
                return true;
            }
            delivered -= row.Take;
        }
        return false;
    }
}
