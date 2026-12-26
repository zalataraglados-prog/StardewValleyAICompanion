using System;

namespace StardewAI.Contracts.Training;

/// <summary>Possible native crop IDs, never a prediction of the next RNG draw.</summary>
public static class MixedSeedOutcomes
{
    public static bool IsMixed(string id) => id is "770" or "MixedFlowerSeeds";

    // Stardew 1.6.15 Crop.ResolveSeedId, including the spring 473 -> 472 substitution.
    public static string[] Possible(string id, string season, bool island)
    {
        if (!IsMixed(id)) return new[] { id };
        if (island && id == "770") return new[] { "479", "833", "481", "478" };
        return (id, season.ToLowerInvariant()) switch
        {
            ("770", "spring") => new[] { "472", "474", "475" },
            ("770", "summer") => new[] { "487", "483", "482", "484" },
            ("770", "fall") => new[] { "487", "488", "489", "490" },
            ("770", "winter") => new[] { "472", "474", "475", "487", "483", "482", "484", "488", "489", "490" },
            ("MixedFlowerSeeds", "spring") => new[] { "427", "429" },
            ("MixedFlowerSeeds", "summer") => new[] { "455", "453", "431" },
            ("MixedFlowerSeeds", "fall") => new[] { "431", "425" },
            ("MixedFlowerSeeds", "winter") => new[] { "427", "429", "455", "453", "431", "425" },
            _ => Array.Empty<string>()
        };
    }
}
