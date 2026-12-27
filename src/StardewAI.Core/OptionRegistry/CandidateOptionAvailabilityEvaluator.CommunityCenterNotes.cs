using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.State;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.OptionRegistry;

public sealed partial class CandidateOptionAvailabilityEvaluator
{
    // The tile may not exist until MakeMapModifications runs on entry. Older projections
    // without the native bits retain their previous behaviour rather than implying zero.
    internal static Dictionary<int, bool?>? RemoteCommunityCenterNotes(JsonElement progress, JsonElement rows)
    {
        if (!progress.TryGetProperty("bundles", out var bundles) || bundles.ValueKind != JsonValueKind.Object ||
            rows.GetArrayLength() != ReadInt(progress, "bundle_data_row_count") ||
            bundles.EnumerateObject().Count() != rows.GetArrayLength())
            return null;

        var completeCount = 0;
        var pendingAreas = new HashSet<int>();
        var seen = new HashSet<int>();
        foreach (var row in rows.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object || ReadString(row, "projection_status") != "exact" ||
                NullableReadInt(row, "area_id") is not int area || NullableReadInt(row, "bundle_id") is not int id ||
                !seen.Add(id) || !bundles.TryGetProperty(id.ToString(CultureInfo.InvariantCulture), out var bits) ||
                bits.ValueKind != JsonValueKind.Array || bits.GetArrayLength() < 3 || bits.GetArrayLength() % 3 != 0)
                return null;

            // numberOfCompleteBundles tests every bit. shouldNoteAppearInArea only tests
            // the ingredient prefix of each native triple-sized array for pending work.
            var firstMissing = -1;
            var ingredientCount = bits.GetArrayLength() / 3;
            var index = 0;
            foreach (var bit in bits.EnumerateArray())
            {
                if (bit.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    return null;
                if (!bit.GetBoolean() && firstMissing < 0)
                    firstMissing = index;
                index++;
            }
            if (firstMissing < 0)
                completeCount++;
            else if (firstMissing < ingredientCount)
            {
                if (ReadBool(row, "area_complete") is not bool areaComplete)
                    return null;
                if (!areaComplete)
                    pendingAreas.Add(area);
            }
        }

        var notes = new Dictionary<int, bool?>();
        for (var area = 0; area < 6; area++)
            notes[area] = pendingAreas.Contains(area) && CommunityCenterNoteRules.MeetsBundleThreshold(area, completeCount) == true;
        return notes;
    }
}
