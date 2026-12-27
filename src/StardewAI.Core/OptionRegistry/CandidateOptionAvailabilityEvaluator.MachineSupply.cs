using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Core.Infrastructure;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.OptionRegistry;

public sealed partial class CandidateOptionAvailabilityEvaluator
{
    internal const string MachineFreeUnits = "machine_input_free_units";

    // PlaceInMachine reduces additional items through the ID index before
    // consuming the selected input. A free stack behind a held one may be unreachable.
    internal static string? MachineExtras(SnapshotEnvelope snapshot, StrategyCommitmentLedger? ledger,
        JsonElement data, JsonElement input, out IReadOnlyDictionary<string, int> limits,
        out Dictionary<string, int> amounts, IReadOnlyDictionary<string, int>? physical = null,
        Dictionary<string, HashSet<int>>? afterBarrier = null)
    {
        limits = physical ?? InventoryStacksByQualifiedId(snapshot);
        amounts = new(StringComparer.Ordinal);
        var prediction = input.TryGetProperty("predicted_output", out var p) && p.ValueKind == JsonValueKind.Object
            ? p : default;
        var source = AdditionalInputSource(data, ReadString(input, "qualified_item_id"), ReadString(input, "item_id"),
            prediction.ValueKind == JsonValueKind.Object ? ReadString(prediction, "matched_rule_id") : "");
        var count = source.ValueKind == JsonValueKind.Object ? ReadInt(source, "additional_consumed_item_count") : 0;
        var predicted = prediction.ValueKind == JsonValueKind.Object ? ReadInt(prediction, "additional_consumed_item_count") : 0;
        var fromProbe = count <= 0;
        if (fromProbe && predicted <= 0) return null;
        const string missing = "machine_additional_consumption_incomplete";
        if (fromProbe) source = prediction;
        if (!source.TryGetProperty(fromProbe ? "consumed_additional_items" : "additional_consumed_items", out var rows) ||
            rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() != (fromProbe ? predicted : count))
            return missing;
        var held = ledger?.MaterialReservations.Where(r => r.Status == StrategyCommitmentStatuses.Active &&
            r.NodeId == "player:" + ledger.PlayerId).ToArray() ?? [];
        var available = new Dictionary<string, int>(limits, StringComparer.OrdinalIgnoreCase);
        limits = available;
        foreach (var row in rows.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object) return missing;
            var id = NormalizeObjectQualifiedId(ReadString(row, "qualified_item_id"), ReadString(row, "item_id"));
            var amount = ReadInt(row, fromProbe ? "required_count" : "amount");
            if (id.Length == 0 || amount <= 0 || amount > int.MaxValue - amounts.GetValueOrDefault(id)) return missing;
            if (!amounts.ContainsKey(id) && held.Any(r => r.QualifiedItemId == id))
            {
                if (!long.TryParse(ledger!.PlayerId, out var actor) || snapshot.PlayerId.Value != ledger.PlayerId ||
                    snapshot.SaveId.Value != ledger.SaveId) return missing;
                var excluded = afterBarrier is null ? null : new HashSet<int>();
                var error = NativeIdReductionSupply.ReadLimit(snapshot, held, actor, row, id, available.GetValueOrDefault(id),
                    "native_stacks", "machine_additional", out var prefix, excluded);
                if (error is not null) return error;
                if (excluded is { Count: > 0 }) afterBarrier![id] = excluded;
                available[id] = prefix;
            }
            amounts[id] = amounts.GetValueOrDefault(id) + amount;
            if (amounts[id] > available.GetValueOrDefault(id)) return "machine_additional_input_not_available";
        }
        return null;
    }
}
