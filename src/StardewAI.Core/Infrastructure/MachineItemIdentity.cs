using System;

namespace StardewAI.Core.Infrastructure;

// A raw item id is local to its registry. Never index a qualified observation
// a second time by its suffix: an object and a machine can share that suffix.
internal static class MachineItemIdentity
{
    internal static string Object(string qualified, string raw) => Resolve(qualified, raw, "(O)");

    internal static string Machine(string qualified, string raw) => Resolve(qualified, raw, "(BC)");

    internal static bool Matches(string required, string qualified, string raw) =>
        !string.IsNullOrWhiteSpace(required) && Object(required, "") == Object(qualified, raw);

    internal static string Quest(string type, string id)
    {
        if (id.StartsWith("(", StringComparison.Ordinal)) return id;
        // Legacy machine-crafting requests used an unqualified target. A bare
        // delivery or harvest target is not evidence for a big craftable.
        return type switch
        {
            "CraftingQuest" => Machine("", id),
            "ItemDeliveryQuest" or "ItemHarvestQuest" or "ResourceCollectionQuest" or "FishingQuest" => Object("", id),
            _ => ""
        };
    }

    private static string Resolve(string qualified, string raw, string prefix)
    {
        if (qualified.StartsWith("(", StringComparison.Ordinal)) return qualified;
        if (raw.StartsWith("(", StringComparison.Ordinal)) return raw;
        var id = string.IsNullOrWhiteSpace(qualified) ? raw : qualified;
        return string.IsNullOrWhiteSpace(id) ? "" : prefix + id;
    }
}
